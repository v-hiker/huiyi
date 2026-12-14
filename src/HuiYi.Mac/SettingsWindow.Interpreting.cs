using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using HuiYi.Audio;
using HuiYi.Localization;
using HuiYi.Speak;

namespace HuiYi.Mac;

/// 同声传译: hold a key and speak, the translation is said into BlackHole (the Windows app's 同声传译
/// tab, with BlackHole for VB-CABLE and the Mac's own voices for Windows').
public sealed partial class SettingsWindow
{
    private ComboBox? speakTargetBox, speakMicBox, voiceBox, cloneProviderBox, cloneModelBox;
    private DockPanel? keyBlockedRow, voiceRow;
    private TextBlock? virtualMicText, virtualMicHelp, voiceHelp, voiceMissingText, cloneKeyStatus, cloneStatus;
    private StackPanel? virtualMicButtons, voiceMissing, clonePanel;
    private CheckBox? routeOn, cloneOn;
    private TextBox? cloneKeyBox, clonePromptBox, cloneVoiceIdBox;
    private Button? virtualMicDownload, virtualMicCopy;
    private Button? cloneKeyClear, cloneKeyLink, cloneRecordBtn, cloneImportBtn, clonePreviewBtn, cloneKeySave;
    private MacVoiceSampleRecorder? voiceRecorder;
    private CancellationTokenSource? voiceCloneCts;
    private bool cloneEnrolling, clonePreviewing, cloneVoiceIdDirty;

    private Control BuildInterpreting()
    {
        var s = model.Settings;

        // 按键说话
        var useCommand = s.SpeakKey == SpeakKey.RightCommand;
        var keys = SegBar(
            Seg(L.T("右 Option"), "speak-key", !useCommand, () => { if (!loading) SetSpeakKey(SpeakKey.RightAlt); }),
            Seg(L.T("右 Command"), "speak-key", useCommand, () => { if (!loading) SetSpeakKey(SpeakKey.RightCommand); }));
        var openPrivacy = Btn(L.T("打开系统设置 ↗"), "ghost", () => MacWindows.Open("x-apple.systempreferences:com.apple.preference.security?Privacy_ListenEvent"));
        DockPanel.SetDock(openPrivacy, Dock.Right);
        keyBlockedRow = new DockPanel
        {
            Margin = new Thickness(0, 8, 0, 0),
            Children =
            {
                openPrivacy,
                new TextBlock
                {
                    Text = L.T("还看不到按键：请在「系统设置 › 隐私与安全性 › 输入监控」里打开会译，然后重新打开会译。"),
                    Foreground = Palette.Warn, FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };
        speakTargetBox = Combo([("auto", L.T("自动（对方用的语言）")), .. Languages.Target.Select(l => (l.Code, l.Name))], s.SpeakTarget, tag =>
        {
            s.SpeakTarget = tag;
            Save();
            RenderVoices();
        }, 220);
        speakMicBox = Combo([("", L.T("自动（系统原来的麦克风）"))], s.SpeakMicId ?? "", tag => { s.SpeakMicId = tag.Length > 0 ? tag : null; Save(); }, 220);
        speakMicBox.MaxWidth = 300;
        var hold = Panel(Overline(L.T("按键说话")),
            Switch(L.T("打开同声传译：按住按键说话，松开后译成对方的语言，播报进会议"), s.SpeakEnabled, on => model.SetSpeak(on)),
            Row(L.T("按住的键"), keys, 10),
            keyBlockedRow,
            Row(L.T("译成"), speakTargetBox),
            Row(L.T("我的麦克风"), speakMicBox));

        // 虚拟麦克风
        virtualMicText = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        virtualMicHelp = Helper();
        virtualMicCopy = Btn(L.T("复制安装命令"), null, async () =>
        {
            var command = MacVirtualMic.NeedsReload ? MacVirtualMic.Reload : MacVirtualMic.Brew;
            if (Clipboard is { } clipboard) await clipboard.SetTextAsync(command);
            model.Say(L.F("已复制：{0}", command));
        });
        virtualMicDownload = Btn(L.T("去官网下载 ↗"), "primary", () => MacWindows.Open(MacVirtualMic.Download));
        virtualMicButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0),
            Children = { virtualMicDownload, virtualMicCopy },
        };
        routeOn = Switch(L.T("打开同声传译时，自动把系统麦克风切到 BlackHole"), s.SpeakRouteMic, on => { s.SpeakRouteMic = on; Save(); }, 12);
        var virtualMic = Panel(Overline(L.T("虚拟麦克风")), virtualMicText, virtualMicHelp, virtualMicButtons, routeOn,
            Helper(L.T("会议软件的麦克风用「默认」就行，对方只听得到翻译后的声音，听不到你的原声。关掉同声传译或退出会译时自动切回原来的麦克风。")));
        RenderVirtualMic();

        // 播报声音
        cloneOn = Switch(L.T("优先用我的声音播报（云端音色克隆）"), s.VoiceClone.Enabled, CloneOnChanged);
        clonePanel = BuildClonePanel();
        voiceBox = Combo([], "", id =>
        {
            s.Voices[SpeakLanguage()] = id;
            Save();
        }, 220);
        voiceBox.MaxWidth = 280;
        var tryVoice = Btn(L.T("▶ 试听"), null, () => _ = TryVoice());
        tryVoice.Margin = new Thickness(8, 0, 0, 0);
        voiceRow = Row(L.T("声音"), new StackPanel { Orientation = Orientation.Horizontal, Children = { voiceBox, tryVoice } });
        var speedLevel = AppSettings.ClampSpeakSpeed(s.SpeakSpeed);
        var speeds = SegBar(
            Seg(L.T("很慢"), "speak-speed", speedLevel == 1, () => { if (!loading) { s.SpeakSpeed = 1; Save(); } }),
            Seg(L.T("较慢"), "speak-speed", speedLevel == 2, () => { if (!loading) { s.SpeakSpeed = 2; Save(); } }),
            Seg(L.T("标准"), "speak-speed", speedLevel == 3, () => { if (!loading) { s.SpeakSpeed = 3; Save(); } }),
            Seg(L.T("较快"), "speak-speed", speedLevel == 4, () => { if (!loading) { s.SpeakSpeed = 4; Save(); } }),
            Seg(L.T("很快"), "speak-speed", speedLevel == 5, () => { if (!loading) { s.SpeakSpeed = 5; Save(); } }));
        voiceMissingText = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };
        voiceMissing = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Children = { voiceMissingText } };
        voiceHelp = Helper();
        var openVoices = Btn(L.T("打开系统语音设置 ↗"), "ghost", () => MacWindows.Open("x-apple.systempreferences:com.apple.Accessibility-Settings.extension?SpokenContent"));
        openVoices.HorizontalAlignment = HorizontalAlignment.Left;
        openVoices.Margin = new Thickness(-6, 2, 0, 0);
        var voices = Panel(Overline(L.T("播报声音")), cloneOn, clonePanel,
            new Border { Height = 1, Background = Palette.Solid(0xEE, 0xF0, 0xF5), Margin = new Thickness(0, 12, 0, 2) },
            voiceRow, Row(L.T("语速"), speeds), voiceMissing, voiceHelp, openVoices,
            Switch(L.T("播报时自己的耳机里也放一遍"), s.SpeakMonitor, on => { s.SpeakMonitor = on; Save(); }, 10));
        RenderVoiceClone(reloadFields: true);
        RenderVoices();
        RenderSpeakState();
        return Pages(hold, virtualMic, voices);
    }

    private void SetSpeakKey(SpeakKey key)
    {
        model.Settings.SpeakKey = key;
        Save();
    }

    /// What can't work yet: the key unseen (输入监控), BlackHole missing.
    private void RenderSpeakState()
    {
        if (keyBlockedRow == null || closing) return;
        keyBlockedRow.IsVisible = model.Settings.SpeakEnabled && model.SpeakKeyBlocked;
    }

    private void RenderVirtualMic()
    {
        if (virtualMicText == null || closing) return;
        var installed = MacVirtualMic.Installed;
        model.VirtualMicSeen(installed);
        var reload = MacVirtualMic.NeedsReload;
        var routed = installed && model.Routing.Routed;
        virtualMicText.Text = installed ? L.T("✓ 已安装 BlackHole 2ch 虚拟麦克风") : reload ? L.T("BlackHole 已安装，还没生效") : L.T("还没有虚拟麦克风");
        virtualMicText.Foreground = installed ? Palette.OnAir : Palette.Ink;
        virtualMicHelp!.Text = installed
            ? routed ? L.T("系统麦克风现在是 BlackHole，播报会送进会议。") : L.T("同声传译打开后，播报会从 BlackHole 送进会议。")
            : reload ? L.F("系统的音频服务还没加载它：在「终端」里运行 {0}（或重启电脑），再回到这里就能识别。", MacVirtualMic.Reload)
            : L.F("同声传译要靠它把译好的声音送进会议。BlackHole 是免费开源的虚拟声卡：去官网下载安装，或在「终端」里运行 {0}。装好后回到这里会自动识别。", MacVirtualMic.Brew);
        virtualMicButtons!.IsVisible = !installed;
        virtualMicDownload!.IsVisible = !reload;
        virtualMicCopy!.Content = reload ? L.T("复制命令") : L.T("复制安装命令");
        routeOn!.IsEnabled = installed;
    }

    /// The language the voice speaks: the one chosen, else the one 自动 resolves to now.
    private string SpeakLanguage()
    {
        var t = TagOf(speakTargetBox);
        var resolved = string.IsNullOrWhiteSpace(t) || t.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? model.Speak?.Target() ?? SpeakEngine.ResolveTarget("auto", null, MacAppModel.SystemLanguages())
            : t;
        return string.IsNullOrWhiteSpace(resolved) || resolved.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "en" : resolved;
    }

    private static string VoiceLabel(MacVoice v) => v.Quality switch
    {
        3 => L.F("{0}（高级）", v.Name),
        2 => L.F("{0}（增强）", v.Name),
        _ => v.Name,
    };

    private void RenderVoices()
    {
        if (voiceBox == null || closing) return;
        var lang = SpeakLanguage();
        var voices = MacVoices.For(lang).ToList();
        var preferred = MacVoices.For(lang, model.Settings.Voices.GetValueOrDefault(lang));
        Fill(voiceBox, voices.Select(v => (v.Id, VoiceLabel(v))), preferred?.Id ?? "");
        var name = L.T(Languages.ChineseName(lang));
        var ming = model.Ai.HasMingVoices && SpeakEngine.MingVoice(lang) != null;
        var missing = voices.Count == 0;
        // With Ming (蚂蚁百灵) for this language the row stays, so its voice can still be tried.
        voiceRow!.IsVisible = !missing || ming;
        voiceMissing!.IsVisible = missing && !ming;
        voiceMissingText!.Text = L.F("这台 Mac 还没有{0}语音", name);
        var cloneOnNow = model.Settings.VoiceClone.Enabled;
        voiceHelp!.Text = cloneOnNow
            ? missing
                ? L.F("已开启「我的声音」。如需离线兜底，可在「系统设置 › 辅助功能 › 朗读内容 › 系统声音」里添加{0}语音。", name)
                : L.F("已开启「我的声音」：云端音色不可用时，自动回退到此系统{0}语音。", name)
            : ming && !model.Settings.Voices.ContainsKey(lang)
                ? L.F("当前使用蚂蚁百灵：{0}默认用 Ming 合成；选一个系统声音则改用它。", name)
                : missing
                    ? L.F("在「系统设置 › 辅助功能 › 朗读内容 › 系统声音 › 管理声音」里添加{0}语音（免费，约几十到几百 MB），装好后重新打开设置就能选、能试听。", name)
                    : L.F("播报{0}时使用的系统语音。「增强」「高级」声音更自然，可以在系统设置里下载。", name);
    }

    private static string PreviewSampleFor(string lang) => lang switch
    {
        "zh-CN" => "你好，我这边能听清楚。",
        "zh-TW" => "你好，我這邊聽得很清楚。",
        "ja" => "こんにちは、よく聞こえています。",
        "ko" => "안녕하세요, 잘 들립니다.",
        "es" => "Hola, te escucho bien.",
        "fr" => "Bonjour, je vous entends bien.",
        "de" => "Hallo, ich höre Sie gut.",
        "pt" => "Olá, estou ouvindo bem.",
        _ => "Hi, I can hear you clearly.",
    };

    private async Task TryVoice()
    {
        var lang = SpeakLanguage();
        if (!await model.EnsureEngines()) return;
        try { await model.Speak!.SayIntoRoom(PreviewSampleFor(lang), lang, intoRoom: false); }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException)
        {
            Log.Debug($"speak: try failed {e.GetType().Name}");
            model.Say(L.T("试听失败：没能打开扬声器"));
        }
    }

    // MARK: 我的声音

    private StackPanel BuildClonePanel()
    {
        cloneProviderBox = Combo([], "", provider =>
        {
            FlushCloneVoiceId();
            model.Settings.VoiceClone.Provider = provider;
            Save();
            cloneKeyBox!.Text = "";
            ClearCloneStatus();
            RenderVoiceClone(reloadFields: true);
        }, 240);
        cloneModelBox = Combo([], "", m =>
        {
            FlushCloneVoiceId();
            model.Settings.VoiceClone.SetModel(CurrentCloneProvider(), m);
            Save();
            ClearCloneStatus();
            RenderVoiceClone(reloadFields: true);
        }, 240);
        cloneKeyStatus = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) };
        cloneKeyLink = Btn(L.T("获取 Key ↗"), "ghost", () =>
        {
            var url = VoiceCloneProvider.Find(CurrentCloneProvider()).KeyUrl;
            if (url.Length > 0) MacWindows.Open(url);
        });
        DockPanel.SetDock(cloneKeyLink, Dock.Right);
        cloneKeyBox = Secret();
        cloneKeyBox.Width = double.NaN;
        cloneKeySave = Btn(L.T("保存"), null, SaveCloneKey);
        cloneKeyClear = Btn(L.T("清除"), "ghost", () =>
        {
            AIKey.Remove(VoiceCloneProvider.KeyId(CurrentCloneProvider()));
            cloneKeyBox.Text = "";
            RenderVoiceClone();
            SetCloneStatus(L.T("已清除独立 API Key"), Palette.Grey);
        });
        var keyButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(8, 0, 0, 0), Children = { cloneKeySave, cloneKeyClear } };
        DockPanel.SetDock(keyButtons, Dock.Right);
        var keyLabel = new TextBlock { Text = "API Key", VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Margin = new Thickness(0, 0, 12, 0) };
        DockPanel.SetDock(keyLabel, Dock.Left);
        clonePromptBox = new TextBox
        {
            Text = VoiceCloneProvider.DefaultSampleText,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 58, MaxHeight = 100, FontSize = 12.5,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        cloneVoiceIdBox = new TextBox { PlaceholderText = L.T("复刻后自动填入，也可粘贴已有音色 ID") };
        cloneVoiceIdBox.TextChanged += (_, _) =>
        {
            if (loading) return;
            var provider = CurrentCloneProvider();
            var value = (cloneVoiceIdBox.Text ?? "").Trim();
            if (value == (model.Settings.VoiceClone.VoiceIdFor(provider) ?? "")) return;
            model.Settings.VoiceClone.SetVoiceId(provider, value);
            cloneVoiceIdDirty = true;
        };
        cloneVoiceIdBox.LostFocus += (_, _) => { if (!loading) FlushCloneVoiceId(); };
        var idLabel = new TextBlock { Text = L.T("音色 ID"), VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Margin = new Thickness(0, 0, 12, 0) };
        DockPanel.SetDock(idLabel, Dock.Left);
        cloneRecordBtn = Btn(L.T("🎙 录制复刻"), "primary", () => _ = CloneRecord());
        cloneImportBtn = Btn(L.T("导入音频"), null, () => _ = CloneImport());
        clonePreviewBtn = Btn(L.T("▶ 试听我的声音"), null, () => _ = ClonePreview());
        cloneStatus = new TextBlock { Classes = { "helper" }, IsVisible = false };
        return new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 0),
            Children =
            {
                Row(L.T("平台"), cloneProviderBox, 0),
                Row(L.T("模型"), cloneModelBox),
                new DockPanel { Margin = new Thickness(0, 8, 0, 4), Children = { cloneKeyLink, cloneKeyStatus } },
                new DockPanel { Margin = new Thickness(0, 0, 0, 4), Children = { keyLabel, keyButtons, cloneKeyBox } },
                new TextBlock { Text = L.T("参考朗读文本"), FontSize = 13, Margin = new Thickness(0, 8, 0, 4) },
                clonePromptBox,
                Helper(L.T("安静环境下朗读 10~15 秒后点击停止并自动复刻；导入硅基流动音频时请填入对应原文")),
                new DockPanel { Margin = new Thickness(0, 10, 0, 4), Children = { idLabel, cloneVoiceIdBox } },
                new WrapPanel { Margin = new Thickness(0, 8, 0, 0), ItemSpacing = 8, LineSpacing = 4, Children = { cloneRecordBtn, cloneImportBtn, clonePreviewBtn } },
                cloneStatus,
            },
        };
    }

    private string CurrentCloneProvider() =>
        TagOf(cloneProviderBox) is { Length: > 0 } p ? p : VoiceCloneProvider.Find(model.Settings.VoiceClone.Provider).Id;

    private void RenderVoiceClone(bool reloadFields = false)
    {
        if (cloneOn == null || closing) return;
        var vc = model.Settings.VoiceClone;
        var info = VoiceCloneProvider.Find(vc.Provider);
        var was = loading;
        loading = true;
        cloneOn.IsChecked = vc.Enabled;
        clonePanel!.IsVisible = vc.Enabled;
        if (!cloneProviderBox!.IsDropDownOpen) Fill(cloneProviderBox, VoiceCloneProvider.All.Select(p => (p.Id, L.T(p.Name))), info.Id);
        var currentModel = vc.ModelFor(info.Id);
        var models = info.Models.Contains(currentModel, StringComparer.Ordinal) ? info.Models : [currentModel, .. info.Models];
        if (!cloneModelBox!.IsDropDownOpen) Fill(cloneModelBox, models.Select(m => (m, m)), currentModel);
        if (reloadFields || !cloneVoiceIdBox!.IsFocused) cloneVoiceIdBox!.Text = vc.VoiceIdFor(info.Id) ?? "";
        loading = was;

        var hasStandalone = AIKey.Read(VoiceCloneProvider.KeyId(info.Id)) != null;
        var creds = VoiceCloneClient.ResolveCredentials(model.Settings, info.Id);
        (cloneKeyStatus!.Text, cloneKeyStatus.Foreground) = hasStandalone ? (L.T("✓ 已保存独立 Key"), Palette.OnAir)
            : creds is { ReusedFromAi: true } ? (L.F("✓ 已复用 AI 服务中的 {0} Key", L.T(info.Name)), Palette.OnAir)
            : (L.T("未配置 Key，请先填写或到「AI 服务」添加"), (IBrush)Palette.Warn);
        cloneKeyClear!.IsVisible = hasStandalone;
        cloneKeyLink!.IsVisible = info.KeyUrl.Length > 0;
        UpdateVoiceCloneButtons();
    }

    private void UpdateVoiceCloneButtons()
    {
        if (cloneRecordBtn == null) return;
        var recording = voiceRecorder?.IsRecording == true;
        var busy = cloneEnrolling || clonePreviewing;
        cloneProviderBox!.IsEnabled = cloneModelBox!.IsEnabled = !recording && !busy;
        cloneKeyBox!.IsEnabled = cloneKeySave!.IsEnabled = cloneKeyClear!.IsEnabled = !recording && !cloneEnrolling;
        cloneVoiceIdBox!.IsEnabled = clonePromptBox!.IsEnabled = !recording && !cloneEnrolling;
        cloneRecordBtn.IsEnabled = !busy;
        cloneImportBtn!.IsEnabled = clonePreviewBtn!.IsEnabled = !recording && !busy;
        if (recording)
        {
            var sec = (int)Math.Floor(voiceRecorder!.ElapsedSeconds);
            cloneRecordBtn.Content = L.F("⏹ 停止并复刻 ({0}:{1:00})", sec / 60, sec % 60);
            cloneRecordBtn.Classes.Remove("primary");
            cloneRecordBtn.Classes.Add("danger");
        }
        else
        {
            cloneRecordBtn.Content = L.T("🎙 录制复刻");
            cloneRecordBtn.Classes.Remove("danger");
            if (!cloneRecordBtn.Classes.Contains("primary")) cloneRecordBtn.Classes.Add("primary");
        }
        clonePreviewBtn.Content = clonePreviewing ? L.T("试听中…") : L.T("▶ 试听我的声音");
    }

    private void SetCloneStatus(string message, IBrush brush)
    {
        if (cloneStatus == null) return;
        cloneStatus.Text = message;
        cloneStatus.Foreground = brush;
        cloneStatus.IsVisible = true;
    }

    private void ClearCloneStatus()
    {
        if (cloneStatus != null) cloneStatus.IsVisible = false;
    }

    private void FlushCloneVoiceId()
    {
        if (!cloneVoiceIdDirty) return;
        cloneVoiceIdDirty = false;
        Save();
    }

    private void CloneOnChanged(bool on)
    {
        FlushCloneVoiceId();
        if (!on && voiceRecorder != null)
        {
            StopAndDisposeRecorder();
            ClearCloneStatus();
        }
        model.Settings.VoiceClone.Enabled = on;
        Save();
        RenderVoiceClone();
        RenderVoices();
    }

    private void SaveCloneKey()
    {
        var key = (cloneKeyBox!.Text ?? "").Trim();
        if (key.Length == 0)
        {
            SetCloneStatus(L.T("请先输入 API Key"), Palette.Warn);
            cloneKeyBox.Focus();
            return;
        }
        if (!AIKey.Save(VoiceCloneProvider.KeyId(CurrentCloneProvider()), key))
        {
            SetCloneStatus(L.T("保存 API Key 失败，请重试"), Palette.Warn);
            return;
        }
        cloneKeyBox.Text = "";
        RenderVoiceClone();
        SetCloneStatus(L.T("✓ 已保存独立 API Key"), Palette.OnAir);
    }

    private void StopAndDisposeRecorder()
    {
        var recorder = voiceRecorder;
        voiceRecorder = null;
        recorder?.Dispose();
    }

    private CancellationTokenSource ReplaceCloneCts()
    {
        try { voiceCloneCts?.Cancel(); } catch (ObjectDisposedException) { }
        var cts = new CancellationTokenSource();
        voiceCloneCts = cts;
        return cts;
    }

    private void ReleaseCloneOperation(CancellationTokenSource cts, Action clear)
    {
        if (ReferenceEquals(voiceCloneCts, cts))
        {
            voiceCloneCts = null;
            clear();
        }
        cts.Dispose();
        if (!closing) UpdateVoiceCloneButtons();
    }

    /// Credentials and, for SiliconFlow, the text read aloud: said when missing.
    private bool CloneReady(string provider, string prompt)
    {
        if (VoiceCloneClient.ResolveCredentials(model.Settings, provider) == null)
        {
            SetCloneStatus(L.T("请先配置 API Key，或到「AI 服务」添加对应平台"), Palette.Warn);
            cloneKeyBox!.Focus();
            return false;
        }
        if (VoiceCloneProvider.Find(provider).NeedsSampleText && string.IsNullOrWhiteSpace(prompt))
        {
            SetCloneStatus(L.T("硅基流动复刻音色需要填写参考音频对应的原文"), Palette.Warn);
            clonePromptBox!.Focus();
            return false;
        }
        return true;
    }

    private async Task CloneRecord()
    {
        if (cloneEnrolling || clonePreviewing) return;
        if (voiceRecorder is { } active)
        {
            await FinishRecordingAndEnroll(active);
            return;
        }
        if (!CloneReady(CurrentCloneProvider(), clonePromptBox!.Text ?? "")) return;
        if (MacPermissions.Microphone == MacPermission.NotAsked && !await Task.Run(MacPermissions.RequestMicrophone))
        {
            SetCloneStatus(L.T("会译没有使用麦克风的权限：请在「系统设置 › 隐私与安全性 › 麦克风」里允许会译。"), Palette.Warn);
            return;
        }
        StopAndDisposeRecorder();
        var recorder = new MacVoiceSampleRecorder(model.Routing.MyMicId);
        recorder.ElapsedChanged += sec => Dispatcher.UIThread.Post(() =>
        {
            if (closing || !ReferenceEquals(voiceRecorder, recorder) || !recorder.IsRecording) return;
            var total = (int)Math.Floor(sec);
            cloneRecordBtn!.Content = L.F("⏹ 停止并复刻 ({0}:{1:00})", total / 60, total % 60);
            SetCloneStatus(L.F("正在录制参考音频… {0}:{1:00}（建议朗读 10~15 秒，最长 30 秒）", total / 60, total % 60), Palette.Primary);
        });
        recorder.AutoStopped += () => Dispatcher.UIThread.Post(() =>
        {
            if (!closing && ReferenceEquals(voiceRecorder, recorder)) _ = FinishRecordingAndEnroll(recorder);
        });
        recorder.Failed += err => Dispatcher.UIThread.Post(() =>
        {
            if (closing || !ReferenceEquals(voiceRecorder, recorder)) return;
            StopAndDisposeRecorder();
            SetCloneStatus(err, Palette.Warn);
            UpdateVoiceCloneButtons();
        });
        voiceRecorder = recorder;
        recorder.Start();
        if (!recorder.IsRecording)
        {
            StopAndDisposeRecorder();
            UpdateVoiceCloneButtons();
            return;
        }
        UpdateVoiceCloneButtons();
        SetCloneStatus(L.F("正在录制参考音频… {0}:{1:00}（建议朗读 10~15 秒，最长 30 秒）", 0, 0), Palette.Primary);
    }

    private async Task FinishRecordingAndEnroll(MacVoiceSampleRecorder recorder)
    {
        if (closing || !ReferenceEquals(voiceRecorder, recorder)) return;
        var provider = CurrentCloneProvider();
        var prompt = (clonePromptBox!.Text ?? "").Trim();
        voiceRecorder = null;
        cloneEnrolling = true;
        var cts = ReplaceCloneCts();
        UpdateVoiceCloneButtons();
        try
        {
            var (wav, seconds) = await Task.Run(() =>
            {
                try { return recorder.StopAndBuildWav(); }
                finally { recorder.Dispose(); }
            });
            if (closing || cts.IsCancellationRequested) return;
            if (seconds < MacVoiceSampleRecorder.MinSeconds)
            {
                SetCloneStatus(L.F("录音时长不足 {0:0} 秒，请至少朗读 3 秒后重试", MacVoiceSampleRecorder.MinSeconds), Palette.Warn);
                return;
            }
            if (!CloneReady(provider, prompt)) return;
            await EnrollAudio(provider, wav, "sample.wav", prompt, cts.Token);
        }
        finally
        {
            ReleaseCloneOperation(cts, () => cloneEnrolling = false);
        }
    }

    private async Task CloneImport()
    {
        if (voiceRecorder != null || cloneEnrolling || clonePreviewing) return;
        var provider = CurrentCloneProvider();
        var prompt = (clonePromptBox!.Text ?? "").Trim();
        if (!CloneReady(provider, prompt)) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("选择参考音频文件"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(L.T("音频文件")) { Patterns = ["*.wav", "*.mp3", "*.m4a"] }, FilePickerFileTypes.All],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        if (closing || voiceRecorder != null || cloneEnrolling || clonePreviewing) return;
        var fi = new FileInfo(path);
        if (!fi.Exists) { SetCloneStatus(L.T("未找到所选音频文件"), Palette.Warn); return; }
        if (fi.Length == 0) { SetCloneStatus(L.T("所选音频文件为空"), Palette.Warn); return; }
        if (fi.Length > 10L * 1024 * 1024) { SetCloneStatus(L.T("音频文件不能超过 10 MB，请剪短后重试"), Palette.Warn); return; }
        cloneEnrolling = true;
        var cts = ReplaceCloneCts();
        UpdateVoiceCloneButtons();
        try
        {
            byte[] audio;
            try { audio = await File.ReadAllBytesAsync(path, cts.Token); }
            catch (OperationCanceledException)
            {
                if (!closing) SetCloneStatus(L.T("已取消音色复刻"), Palette.Grey);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Debug($"voice-clone: read file failed {e.GetType().Name}");
                if (!closing) SetCloneStatus(L.T("读取音频文件失败，请检查文件权限后重试"), Palette.Warn);
                return;
            }
            await EnrollAudio(provider, audio, Path.GetFileName(path), prompt, cts.Token);
        }
        finally
        {
            ReleaseCloneOperation(cts, () => cloneEnrolling = false);
        }
    }

    private async Task EnrollAudio(string provider, byte[] audio, string fileName, string? prompt, CancellationToken ct)
    {
        if (closing || ct.IsCancellationRequested) return;
        SetCloneStatus(L.T("正在上传参考音频并复刻音色，请稍候…"), Palette.Primary);
        try
        {
            var voiceId = await model.Ai.EnrollVoiceAsync(provider, audio, fileName, prompt, ct);
            if (closing) return;
            model.Settings.VoiceClone.SetVoiceId(provider, voiceId);
            cloneVoiceIdDirty = false;
            Save();
            var was = loading;
            loading = true;
            if (CurrentCloneProvider() == provider) cloneVoiceIdBox!.Text = voiceId;
            loading = was;
            SetCloneStatus(L.T("✓ 音色复刻成功，可点击「▶ 试听我的声音」确认效果"), Palette.OnAir);
        }
        catch (OperationCanceledException)
        {
            if (!closing) SetCloneStatus(L.T("已取消音色复刻"), Palette.Grey);
        }
        catch (Exception e) when (e is AiException or HttpRequestException or InvalidDataException or IOException)
        {
            Log.Debug($"voice-clone: enroll failed {e.GetType().Name}");
            if (!closing) SetCloneStatus(VoiceCloneError(e, isEnroll: true), Palette.Warn);
        }
    }

    private async Task ClonePreview()
    {
        if (voiceRecorder != null || cloneEnrolling || clonePreviewing) return;
        FlushCloneVoiceId();
        var provider = CurrentCloneProvider();
        if (!CloneReady(provider, "-")) return;
        if (string.IsNullOrWhiteSpace(model.Settings.VoiceClone.VoiceIdFor(provider)))
        {
            SetCloneStatus(L.T("请先录制/导入复刻音色，或粘贴已有音色 ID"), Palette.Warn);
            cloneVoiceIdBox!.Focus();
            return;
        }
        clonePreviewing = true;
        var cts = ReplaceCloneCts();
        UpdateVoiceCloneButtons();
        SetCloneStatus(L.T("正在合成试听语音…"), Palette.Primary);
        try
        {
            if (!await model.EnsureEngines())
            {
                if (!closing) SetCloneStatus(L.T("播报引擎尚未就绪，请先完成识别模型下载"), Palette.Warn);
                return;
            }
            if (closing || cts.IsCancellationRequested) return;
            var lang = SpeakLanguage();
            await model.Speak!.PreviewClonedVoiceAsync(PreviewSampleFor(lang), lang, cts.Token);
            if (!closing) SetCloneStatus(L.T("✓ 试听播放完成"), Palette.OnAir);
        }
        catch (OperationCanceledException)
        {
            if (!closing) ClearCloneStatus();
        }
        catch (Exception e) when (e is AiException or HttpRequestException or InvalidDataException or InvalidOperationException or IOException)
        {
            Log.Debug($"voice-clone: preview failed {e.GetType().Name}");
            if (!closing) SetCloneStatus(VoiceCloneError(e, isEnroll: false), Palette.Warn);
        }
        finally
        {
            ReleaseCloneOperation(cts, () => clonePreviewing = false);
        }
    }

    private static string VoiceCloneError(Exception e, bool isEnroll) => e switch
    {
        AiException { Failure: AiFailure.NoKey } => L.T("未配置 API Key 或音色 ID，请检查后重试"),
        AiException { Failure: AiFailure.InvalidKey } => L.T("API Key 无效或没有权限，请检查后重新填写"),
        AiException { Failure: AiFailure.Forbidden, Detail: var detail } => AiClient.FormatForbiddenError(detail),
        AiException { Failure: AiFailure.RateLimited } => L.T("请求过于频繁或额度不足，请稍后再试"),
        AiException { Failure: AiFailure.Timeout } => L.T("请求超时，请检查网络连接后重试"),
        AiException { Failure: AiFailure.Network } => L.T("无法连接到云端服务，请检查网络或代理设置"),
        AiException { Failure: AiFailure.Http } => isEnroll
            ? L.T("云端复刻请求被拒绝，请检查模型、音频格式或音色配额")
            : L.T("云端合成请求被拒绝，请检查模型与音色 ID 是否匹配"),
        AiException { Failure: AiFailure.Parse } => L.T("云端返回格式异常，请稍后重试"),
        InvalidDataException => L.T("云端未返回有效音频，请检查音色 ID 与模型"),
        _ => isEnroll ? L.T("音色复刻失败，请检查网络、Key 与参考音频后重试") : L.T("试听失败，请检查网络、Key 与音色 ID 后重试"),
    };

    /// My microphones for 同声传译 (BlackHole left out), filled with the room's list.
    private void FillSpeakMics(IReadOnlyList<MacInputDevice> inputs)
    {
        if (speakMicBox == null || speakMicBox.IsDropDownOpen) return;
        Fill(speakMicBox, [("", L.T("自动（系统原来的麦克风）")), .. inputs.Where(d => !MacVirtualMic.IsVirtual(d.Name)).Select(d => (d.Id, d.Name))],
            model.Settings.SpeakMicId ?? "");
    }
}
