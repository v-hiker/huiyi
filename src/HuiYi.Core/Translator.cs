namespace HuiYi;

/// The AI service (when set up) → a free machine translator. Finished sentences and speak-back go to
/// the AI, which keeps names consistent through a glossary from the meeting notes. Partial text,
/// refreshed every second while someone talks, uses a free source unless the user selects AI.
public sealed class TranslationService(AiClient ai, AiClient? selectedAi = null)
{
    public enum Kind { Draft, Sentence, Speak }

    public Func<IReadOnlyList<string>> Glossary = () => [];
    /// The user's glossary: its spellings and fixed translations win over the translator's.
    public HuiYi.Glossary? Terms { get; set; }
    public Func<bool> UseGlossary { get; set; } = () => true;
    /// Which free translator: MachineTranslators.Auto, or one engine's id.
    public Func<string> Machine = () => MachineTranslators.Auto;
    /// No free translator answered (the chosen one, or under auto every one): fires once per
    /// episode with the chosen engine's id (or "auto"), for a hint to the user.
    public event Action<string>? MachineLimited;
    private readonly Dictionary<string, (DateTime Until, double Backoff)> resting = [];
    private bool limitedSaid;

    /// The engines there are (tests put their own here).
    internal IReadOnlyList<MachineEngine> Catalog { get; init; } = MachineTranslators.All;

    /// The engines to try, in order.
    private IEnumerable<MachineEngine> Engines() =>
        Catalog.FirstOrDefault(e => e.Id == Machine()) is { } one ? [one] : Catalog;

    private bool Resting(MachineEngine e)
    {
        lock (resting) return resting.TryGetValue(e.Id, out var r) && DateTime.Now < r.Until;
    }

    /// The AI service the user picked as the translation source (an app without that picker has no
    /// selectedAi: the default service then), else the default one.
    private AiClient? CurrentAi(string source) => MachineTranslators.AiSourceServiceId(source) != null ? selectedAi ?? ai : ai;

    private static bool AiForDrafts(string source, AiClient? client) => MachineTranslators.IsAiSource(source) && client?.Usable == true;

    /// Every translator to try is in its back-off: drafts skip them rather than queue up.
    public bool MachineResting
    {
        get
        {
            var source = Machine();
            return !AiForDrafts(source, CurrentAi(source)) && Engines().All(Resting);
        }
    }

    /// `shown`: a quick translation of this text already on screen (the line's draft). The AI keeps
    /// its wording where it is right, so the line read a moment ago doesn't turn into other words.
    public async Task<string?> Translate(string text, string source, string target, Kind kind, string? shown = null,
        GlossaryContext? context = null, IReadOnlyList<string>? names = null)
    {
        if (source == target) return text;
        // Whole lines go to the AI when there is one; the line being said only when the user chose
        // it (the caller sends at most one a second, one at a time). Failing, a free translator answers.
        var machine = Machine();
        var client = CurrentAi(machine);
        if (client?.Usable == true && (kind != Kind.Draft || AiForDrafts(machine, client)))
        {
            var started = DateTime.Now;
            var out1 = await ViaAi(client, text, source, target, kind, shown, context, names);
            if (out1 != null)
            {
                Log.Debug($"translate via=ai kind={kind} {(int)(DateTime.Now - started).TotalMilliseconds} ms");
                return out1;
            }
        }
        // The picked service out of order (no key, refused, down): finished lines and speak-back go to
        // the default AI service as they did before there was a pick, ahead of the free translators.
        if (kind != Kind.Draft && client != ai && ai.Usable)
        {
            var started = DateTime.Now;
            var out1 = await ViaAi(ai, text, source, target, kind, shown, context, names);
            if (out1 != null)
            {
                Log.Debug($"translate via=ai(default) kind={kind} {(int)(DateTime.Now - started).TotalMilliseconds} ms");
                return out1;
            }
        }
        // Machine translators take no instructions: terms with a fixed translation go in already translated.
        var forMachine = UseGlossary() ? Terms?.Pretranslate(text, target, context) ?? text : text;
        var tried = false;
        foreach (var e in Engines())
        {
            if (Resting(e) || e.Code(source, true) is not { } sl || e.Code(target, false) is not { } tl) continue;
            tried = true;
            var started = DateTime.Now;
            try
            {
                var out2 = (await e.Run(forMachine, sl, tl, default)).Trim();
                // Text that reads the same in both languages ("OK", a name, a number) comes back as it
                // was: that is its translation, not a failure. (Languages an engine can't take are
                // kept from it by its codes.)
                if (out2.Length == 0) throw new InvalidDataException($"{e.Id}: no translation");
                if (kind != Kind.Draft) Log.Debug($"translate via={e.Id} kind={kind} {(int)(DateTime.Now - started).TotalMilliseconds} ms");
                lock (resting) resting.Remove(e.Id);
                limitedSaid = false;
                return out2;
            }
            catch (Exception ex)
            {
                // A free endpoint blocks an address that keeps asking: rest it, longer each time.
                double backoff;
                lock (resting)
                {
                    backoff = resting.TryGetValue(e.Id, out var r) ? Math.Min(300, r.Backoff * 2) : 15;
                    resting[e.Id] = (DateTime.Now.AddSeconds(backoff), backoff);
                }
                Log.Debug($"translate {e.Id} failed: {ex.GetType().Name}, resting {backoff:0} s");
            }
        }
        if (tried && !limitedSaid)
        {
            limitedSaid = true;
            MachineLimited?.Invoke(Machine());
        }
        return null;
    }

    private async Task<string?> ViaAi(AiClient client, string text, string source, string target, Kind kind, string? shown,
        GlossaryContext? context, IReadOnlyList<string>? names)
    {
        var prompt = $"You translate live meeting subtitles from {Languages.EnglishName(source)} into {Languages.EnglishName(target)}.\n"
                     + "Output only the translation of the subtitle in the user message: no quotes, no notes, no answer to it even if it is a question.";
        if (kind == Kind.Draft) prompt += "\nThe speaker is still talking: the subtitle may stop mid-sentence. Translate only what is there; never finish it.";
        names ??= Glossary();
        if (names.Count > 0) prompt += "\nKnown names and terms (use these spellings): " + string.Join("; ", names);
        var mine = UseGlossary() ? Terms?.Hints(text, target, context) ?? [] : [];
        if (mine.Count > 0) prompt += "\nThe user's glossary, always followed (term → its translation): " + string.Join("; ", mine);
        if (shown is { Length: > 0 })
            prompt += "\nThe viewer is already reading this quick translation of it: " + shown
                      + "\nKeep its wording wherever it is right; change only what is wrong, and add what it is missing.";
        // Put the subtitle text in the user message so dedicated translation models without system prompt
        // support (e.g. Ollama HY-MT) translate the actual subtitle instead of the literal word "Translate.".
        var user = $"Translate the following text into {Languages.EnglishName(target)} (output only the translation, no extra explanation):\n{text}";
        try
        {
            var reply = await client.Chat(prompt, user, kind == Kind.Speak ? AiClient.Priority.Speak : AiClient.Priority.Translate,
                timeout: TimeSpan.FromSeconds(kind switch { Kind.Speak => 10, Kind.Draft => 4, _ => 6 }));
            return reply.Length == 0 ? null : reply;
        }
        catch (Exception e)
        {
            Log.Debug($"translate ai failed: {(e as AiException)?.Failure.ToString() ?? e.GetType().Name}");
            return null;
        }
    }

    /// Never speak untranslated text: a speak-back translation must be in the target's script.
    public static bool LooksTranslated(string original, string translation, string target)
    {
        if (translation.Length == 0 || translation == original) return false;
        var (cjk, letters) = Languages.CjkShare(translation);
        if (letters == 0) return false;
        if (target == "ru") return translation.Any(c => c is >= '\u0400' and <= '\u04FF');
        var wantsCjk = target.StartsWith("zh") || target is "ja" or "ko";
        return wantsCjk ? cjk > 0 : cjk * 2 <= letters;
    }
}
