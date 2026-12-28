using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace HuiYi.App;

/// The little box for naming a speaker from the live panel. The panel never takes focus (it would
/// steal it from the meeting app), so typing needs a window of its own: it opens under the name,
/// takes the keyboard, and closes on Enter, Esc or a click elsewhere.
public sealed class SpeakerNameWindow : Window
{
    private readonly TextBox box;
    private readonly Action<string> save;
    private bool done;

    /// `at`: where to open, in screen DIPs. `save` gets the new name ("" puts 发言人 N back).
    public static void Ask(Point at, int number, string current, Action<string> save, bool? dark = null) =>
        new SpeakerNameWindow(at, number, current, save, isNew: false, dark ?? Theme.IsDark).Show();

    /// Prompts for a new speaker name when moving a single transcript line to a brand-new speaker.
    public static void AskNew(Point at, Action<string> save, bool? dark = null) =>
        new SpeakerNameWindow(at, 0, "", save, isNew: true, dark ?? Theme.IsDark).Show();

    /// Developer snapshot: the box as it opens, not shown.
    public static Window ForSnapshot(int number, string current, bool? dark = null) =>
        new SpeakerNameWindow(new Point(0, 0), number, current, _ => { }, isNew: false, dark ?? Theme.IsDark);

    private SpeakerNameWindow(Point at, int number, string current, Action<string> save, bool isNew, bool dark)
    {
        this.save = save;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        WindowStartupLocation = WindowStartupLocation.Manual;

        var surface = dark ? new SolidColorBrush(Color.FromRgb(0x1F, 0x23, 0x33)) : Theme.Surface;
        var line = dark ? new SolidColorBrush(Color.FromRgb(0x3A, 0x3F, 0x55)) : Theme.Line;
        var titleInk = dark ? new SolidColorBrush(Color.FromRgb(0xF2, 0xF3, 0xF8)) : Theme.Ink;
        var muted = dark ? new SolidColorBrush(Color.FromRgb(0x8E, 0x94, 0xA8)) : Theme.Grey;

        box = UiText.Bind(new TextBox
        {
            Style = (Style)Application.Current.FindResource(dark ? "NightField" : "Field"), Tag = L.T("例如：张三、Daniel"),
            Text = current, FontSize = 14, Margin = new Thickness(0, 10, 0, 0),
        }, ("Tag", () => L.T("例如：张三、Daniel")));
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Commit(box.Text.Trim());
            else if (e.Key == Key.Escape) Close();
        };

        var buttons = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        var ok = UiText.Bind(new Button { Content = L.T("保存"), Style = (Style)Application.Current.FindResource("PrimaryBtn"), Padding = new Thickness(16, 4, 16, 4) }, ("Content", () => L.T("保存")));
        ok.Click += (_, _) => Commit(box.Text.Trim());
        var cancel = UiText.Bind(new Button { Content = L.T("取消"), Style = (Style)Application.Current.FindResource(dark ? "NightBtn" : "Btn"), Margin = new Thickness(0, 0, 8, 0) }, ("Content", () => L.T("取消")));
        cancel.Click += (_, _) => Close();
        DockPanel.SetDock(ok, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        if (current.Length > 0)
        {
            var reset = UiText.Bind(new Button
            {
                Content = L.F("恢复为发言人 {0}", number), Style = (Style)Application.Current.FindResource("GhostBtn"),
                Foreground = muted, Margin = new Thickness(-6, 0, 0, 0),
            }, ("Content", () => L.F("恢复为发言人 {0}", number)));
            reset.Click += (_, _) => Commit("");
            DockPanel.SetDock(reset, Dock.Left);
            buttons.Children.Add(reset);
        }

        var body = new StackPanel { Width = 280 };
        body.Children.Add(UiText.Bind(new TextBlock
        {
            Text = isNew ? L.T("新建发言人") : L.F("给「发言人 {0}」起个名字", number), FontSize = 13, FontWeight = FontWeights.SemiBold,
            Foreground = titleInk,
        }, ("Text", () => isNew ? L.T("新建发言人") : L.F("给「发言人 {0}」起个名字", number))));
        body.Children.Add(box);
        body.Children.Add(UiText.Bind(new TextBlock
        {
            Text = isNew ? L.T("输入新发言人的名字，这句会归到 TA 名下。") : L.T("这场会议里这个人说的话都会显示这个名字，纪要里也会用它。"), FontSize = 11, Foreground = muted,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
        }, ("Text", () => isNew ? L.T("输入新发言人的名字，这句会归到 TA 名下。") : L.T("这场会议里这个人说的话都会显示这个名字，纪要里也会用它。"))));
        body.Children.Add(buttons);
        Content = new Border
        {
            Background = surface, BorderBrush = line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(8), Child = body,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = dark ? 0.35 : 0.16, Color = Color.FromRgb(0x1B, 0x1E, 0x2B) },
        };

        // Under the name, kept on screen.
        var area = SystemParameters.WorkArea;
        Left = Math.Max(area.Left, Math.Min(at.X - 8, area.Right - 320));
        Top = Math.Max(area.Top, Math.Min(at.Y - 4, area.Bottom - 200));

        Loaded += (_, _) =>
        {
            Activate();
            box.Focus();
            box.SelectAll();
        };
        // Closing deactivates the window, and a second Close() during closing throws: close once.
        Closing += (_, _) => closing = true;
        Deactivated += (_, _) => { if (!done && !closing) Close(); };
    }

    private bool closing;

    private void Commit(string name)
    {
        if (closing) return;
        done = true;
        save(name);
        Close();
    }
}

/// Shared speaker actions for a transcript line in meeting records or the live panel.
public static class LineSpeakerMenu
{
    public static void Open(FrameworkElement anchor, Window owner, AppModel model, string sessionId, LineVM vm, Action onChanged)
    {
        if (model.Store.Snapshot(sessionId) is not { } session) return;
        var voices = SpeakerLabels.VoiceNumbers(session);
        var names = SpeakerLabels.Names(session);
        var mode = model.SpeakerDisplayFor(session);

        var darkSurface = owner is NotesWindow || Theme.IsDark;
        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        if (owner is NotesWindow && !Theme.IsDark)
        {
            // Keep menus over the always-dark live panel dark even when the app is in Light mode.
            menu.Resources["PopupBg"] = new SolidColorBrush(Color.FromRgb(0x1F, 0x23, 0x33));
            menu.Resources["PopupBorder"] = new SolidColorBrush(Color.FromRgb(0x34, 0x3A, 0x52));
            menu.Resources["Ink"] = Theme.NightText;
            menu.Resources["Muted"] = Theme.NightMuted;
            menu.Resources["Faint"] = new SolidColorBrush(Color.FromRgb(0x6E, 0x75, 0x8C));
            menu.Resources["Line"] = new SolidColorBrush(Color.FromRgb(0x2B, 0x30, 0x44));
            menu.Resources["PrimarySoft"] = new SolidColorBrush(Color.FromRgb(0x26, 0x2C, 0x47));
            menu.Resources["Primary"] = new SolidColorBrush(Color.FromRgb(0x7D, 0x88, 0xFF));
        }

        menu.Items.Add(new MenuItem { Header = L.T("改这句的发言人为"), IsEnabled = false });

        foreach (var (voiceId, number) in voices.OrderBy(kv => kv.Value))
        {
            var label = SpeakerLabels.Format(number, names.GetValueOrDefault(number), mode, num => L.F("发言人 {0}", num));
            var isCurrent = !vm.IsMe && vm.Voice == voiceId;
            var item = new MenuItem
            {
                Header = isCurrent ? $"✓  {label}" : label,
                FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal,
            };
            var capturedVoice = voiceId;
            item.Click += (_, _) =>
            {
                if (model.ReassignLineSpeaker(sessionId, vm.Id, "them", capturedVoice))
                {
                    onChanged();
                    model.Say(L.T("已修正这句的发言人"));
                }
            };
            menu.Items.Add(item);
        }

        var meItem = new MenuItem
        {
            Header = vm.IsMe ? $"✓  {L.T("我")}" : L.T("我"),
            FontWeight = vm.IsMe ? FontWeights.SemiBold : FontWeights.Normal,
        };
        meItem.Click += (_, _) =>
        {
            if (model.ReassignLineSpeaker(sessionId, vm.Id, "me", null))
            {
                onChanged();
                model.Say(L.T("已修正这句的发言人"));
            }
        };
        menu.Items.Add(meItem);

        menu.Items.Add(new Separator());

        var newSpeakerItem = new MenuItem { Header = L.T("＋ 设为新发言人…") };
        newSpeakerItem.Click += (_, _) =>
        {
            var at = ScreenPointUnder(anchor, owner);
            SpeakerNameWindow.AskNew(at, name =>
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                if (model.ReassignLineSpeaker(sessionId, vm.Id, "them", null, name))
                {
                    onChanged();
                    model.Say(L.T("已修正这句的发言人"));
                }
            }, dark: darkSurface);
        };
        menu.Items.Add(newSpeakerItem);

        if (vm.Renamable && vm.Voice is { } v && vm.Number is { } num)
        {
            var renameItem = new MenuItem { Header = L.F("重命名「{0}」…", vm.Who) };
            renameItem.Click += (_, _) =>
            {
                var at = ScreenPointUnder(anchor, owner);
                SpeakerNameWindow.Ask(at, num, vm.RawName ?? "", name =>
                {
                    model.RenameVoice(sessionId, v, name);
                    onChanged();
                }, dark: darkSurface);
            };
            menu.Items.Add(renameItem);
        }

        var choices = SpeakerMergeWindow.Choices(session, mode);
        if (!vm.IsMe && choices.Length > 1 && choices.FirstOrDefault(c => c.Voice == vm.Voice) is { } from)
        {
            var mergeItem = UiText.Bind(new MenuItem(),
                (nameof(HeaderedItemsControl.Header), () => L.T("并入其他发言人…")));
            mergeItem.Click += (_, _) =>
            {
                var live = model.Store.LiveId == sessionId;
                var dialog = new SpeakerMergeWindow(from, choices.Where(c => c.Voice != from.Voice), live)
                {
                    Owner = owner,
                };
                if (dialog.ShowDialog() != true || dialog.SelectedVoice is not { } into) return;
                if (!model.MergeVoice(sessionId, from.Voice, into, live))
                {
                    model.Say(L.T("会议或发言人已变化，请重新选择。"));
                    return;
                }
                onChanged();
                model.Say(L.T("已合并发言人"));
            };
            menu.Items.Add(mergeItem);
        }
        if (model.Store.CanUndoVoiceMerge(sessionId))
        {
            var undoItem = UiText.Bind(new MenuItem(),
                (nameof(HeaderedItemsControl.Header), () => L.T("撤销合并发言人")));
            undoItem.Click += (_, _) =>
            {
                if (!model.UndoVoiceMerge(sessionId))
                {
                    model.Say(L.T("合并之后有其他改动，无法撤销。"));
                    return;
                }
                onChanged();
                model.Say(L.T("已撤销合并发言人"));
            };
            menu.Items.Add(undoItem);
        }

        menu.IsOpen = true;
    }

    private static Point ScreenPointUnder(FrameworkElement anchor, Window owner)
    {
        var at = anchor.PointToScreen(new Point(0, anchor.ActualHeight + 2));
        if (PresentationSource.FromVisual(owner)?.CompositionTarget is { } target)
            at = target.TransformFromDevice.Transform(at);
        return at;
    }
}
