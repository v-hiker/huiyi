using HuiYi.Localization;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace HuiYi.App;

/// One transcript line as the windows show it.
public sealed class LineVM : INotifyPropertyChanged
{
    public string Id { get; }
    public double T { get; }
    private readonly string clockTime;
    private readonly string audioTime;
    /// Shows relative audio offset (mm:ss) when local audio replay is available so clicking a line
    /// matches the bottom player clock; otherwise shows the wall-clock time (HH:mm) it was said.
    public string Time => canReplay ? audioTime : clockTime;
    private bool isMe;
    public bool IsMe
    {
        get => isMe;
        private set
        {
            Set(ref isMe, value);
            OnPropertyChanged(nameof(Renamable));
        }
    }
    private string src = "";
    private string? dst;
    private string who = L.T("发言人");
    private Brush whoBrush = Theme.Grey2;

    /// The voice behind the line and its speaker number, once it has one: then the name can be changed.
    public int? Voice { get; private set; }
    private int? number;
    public int? Number
    {
        get => number;
        private set
        {
            Set(ref number, value);
            OnPropertyChanged(nameof(Renamable));
        }
    }
    public bool Renamable => !IsMe && Voice != null && number != null;
    public bool HasName { get; private set; }
    /// The underlying speaker name (without any "(发言人 N)" decoration), for pre-filling rename dialogs.
    public string? RawName { get; private set; }

    public string Src { get => src; set => Set(ref src, value); }
    private IReadOnlyList<LineFix>? fixes;
    /// Words the glossary corrected in Src.
    public IReadOnlyList<LineFix>? Fixes { get => fixes; set => Set(ref fixes, value); }
    private bool starred;
    public bool Starred
    {
        get => starred;
        set
        {
            if (starred == value) return;
            starred = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StarGlyph));
            OnPropertyChanged(nameof(StarBrush));
            OnPropertyChanged(nameof(StarBrushNight));
            OnPropertyChanged(nameof(StarOpacity));
        }
    }
    public string StarGlyph => starred ? "★" : "☆";
    public Brush StarBrush => starred ? (Theme.IsDark ? StarGoldNight : StarGoldLight) : Theme.Grey2;
    public Brush StarBrushNight => starred ? StarGoldNight : Theme.NightMuted;
    public double StarOpacity => starred ? 1.0 : 0.45;

    private static readonly Brush StarGoldLight = FreezeBrush(0xD9, 0x82, 0x2B);
    private static readonly Brush StarGoldNight = FreezeBrush(0xF5, 0xBF, 0x4F);
    private static Brush FreezeBrush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
    public string Who { get => who; set => Set(ref who, value); }
    public Brush WhoBrush { get => whoBrush; set => Set(ref whoBrush, value); }
    public string? Dst
    {
        get => dst;
        set
        {
            Set(ref dst, value);
            OnPropertyChanged(nameof(DstVisibility));
        }
    }
    public Visibility DstVisibility => string.IsNullOrEmpty(dst) ? Visibility.Collapsed : Visibility.Visible;

    private bool canReplay;
    public bool CanReplay
    {
        get => canReplay;
        set
        {
            if (canReplay == value) return;
            canReplay = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ReplayVisibility));
            OnPropertyChanged(nameof(Time));
        }
    }
    public Visibility ReplayVisibility => canReplay ? Visibility.Visible : Visibility.Collapsed;

    private bool isSelecting;
    public bool IsSelecting
    {
        get => isSelecting;
        set
        {
            if (isSelecting == value) return;
            isSelecting = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectBoxVisibility));
        }
    }
    public Visibility SelectBoxVisibility => isSelecting ? Visibility.Visible : Visibility.Collapsed;

    private bool isChecked;
    public bool IsChecked
    {
        get => isChecked;
        set => Set(ref isChecked, value);
    }

    private bool isPlayingActive;
    public bool IsPlayingActive
    {
        get => isPlayingActive;
        set => Set(ref isPlayingActive, value);
    }

    private bool isRangeMode;
    public bool IsRangeMode
    {
        get => isRangeMode;
        set
        {
            if (isRangeMode == value) return;
            isRangeMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RangeCheckVisibility));
        }
    }
    public Visibility RangeCheckVisibility => isRangeMode ? Visibility.Visible : Visibility.Collapsed;

    private bool isRangeSelected;
    public bool IsRangeSelected
    {
        get => isRangeSelected;
        set => Set(ref isRangeSelected, value);
    }

    private bool isRangePreview;
    public bool IsRangePreview
    {
        get => isRangePreview;
        set => Set(ref isRangePreview, value);
    }

    private string rangeTag = "";
    public string RangeTag
    {
        get => rangeTag;
        set
        {
            if (rangeTag == value) return;
            rangeTag = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RangeTagVisibility));
        }
    }
    public Visibility RangeTagVisibility => string.IsNullOrEmpty(rangeTag) ? Visibility.Collapsed : Visibility.Visible;

    /// `start`: the meeting's start, so the line shows the real time it was said.
    public LineVM(TranscriptLine l, DateTime start)
    {
        Id = l.Id;
        T = l.T;
        clockTime = NotesPrompt.ClockAt(start.ToLocalTime(), l.T);
        audioTime = TranscriptExport.Clock(l.T);
        isMe = l.Speaker == "me";
        src = l.Src;
        dst = l.Dst;
        fixes = l.Fixes?.ToList();
        starred = l.Starred == true;
    }

    public void Update(TranscriptLine l, string? rawName, int? number, bool showDst = true,
        SpeakerDisplayMode displayMode = SpeakerDisplayMode.Name, string? shownDst = null, bool canReplay = false)
    {
        Src = l.Src;
        if (!SameFixes(fixes, l.Fixes)) Fixes = l.Fixes?.ToList();
        Starred = l.Starred == true;
        Dst = showDst ? shownDst ?? l.Dst : null;
        IsMe = l.Speaker == "me";
        // Speaker names and transcript text are user content. Only generated labels follow the UI.
        RawName = !string.IsNullOrWhiteSpace(rawName) ? rawName : null;
        HasName = RawName != null;
        Who = IsMe ? L.T("我") : number is { } speaker
            ? SpeakerLabels.Format(speaker, RawName, displayMode, num => L.F("发言人 {0}", num))
            : L.T("发言人");
        Voice = l.Voice;
        Number = number;
        WhoBrush = IsMe ? Theme.Primary : number is { } n ? Theme.Speaker(n) : Theme.Grey2;
        CanReplay = canReplay;
    }

    private static bool SameFixes(IReadOnlyList<LineFix>? a, IReadOnlyList<LineFix>? b) =>
        (a?.Count ?? 0) == (b?.Count ?? 0) && (a == null || a.Zip(b!).All(p => p.First.From == p.Second.From && p.First.To == p.Second.To));

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
    }

    /// Brings `list` in step with a meeting (adds new lines, updates changed ones and every speaker
    /// label: a voice gets its number only after a few lines, and then its earlier lines show it too).
    /// `showDst`: false hides translations (the live panel with translation switched off).
    /// `shown`: the live panel's translations as on screen (see MeetingController.Shown).
    /// `newestFirst`: orders newest utterance at index 0 incrementally (avoids clear/rebuild and order flips).
    public static void Sync(ObservableCollection<LineVM> list, Session s, bool showDst = true,
        Func<string, string?>? shown = null, SpeakerDisplayMode displayMode = SpeakerDisplayMode.Name,
        bool canReplay = false, bool newestFirst = false)
    {
        var numbers = SpeakerLabels.Numbers(s);
        var names = SpeakerLabels.Names(s);
        var present = s.Lines.Select(l => l.Id).ToHashSet();
        for (var i = list.Count - 1; i >= 0; i--)
            if (!present.Contains(list[i].Id)) list.RemoveAt(i);
        var known = list.ToDictionary(v => v.Id);
        for (var i = 0; i < s.Lines.Count; i++)
        {
            var l = newestFirst ? s.Lines[s.Lines.Count - 1 - i] : s.Lines[i];
            if (known.TryGetValue(l.Id, out var vm))
            {
                if (!(i < list.Count && ReferenceEquals(list[i], vm)))
                {
                    var cur = list.IndexOf(vm);
                    if (cur >= 0) list.Move(cur, i);
                    else list.Insert(i, vm);
                }
            }
            else
            {
                vm = new LineVM(l, s.StartedAt);
                known[l.Id] = vm;
                list.Insert(i, vm);
            }
            var number = numbers.TryGetValue(l.Id, out var n) ? n : (int?)null;
            var rawName = number is { } speaker && names.TryGetValue(speaker, out var nm) ? nm : null;
            vm.Update(l, rawName, number, showDst, displayMode, shown?.Invoke(l.Id), canReplay);
        }
    }
}

