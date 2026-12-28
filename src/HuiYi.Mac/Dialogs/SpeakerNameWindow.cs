using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// Names a speaker (or a new one, for a line moved to someone not yet in the meeting): a small card
/// under the name that was clicked. Enter saves, Esc cancels; "" puts 发言人 N back.
public sealed class SpeakerNameWindow : CardWindow<string>
{
    /// Under a name near the screen's edge: moved back inside its work area.
    private void KeepOnScreen()
    {
        if (Screens.ScreenFromWindow(this) is not { } screen) return;
        var area = screen.WorkingArea;
        var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
        var x = Math.Clamp(Position.X, area.X, Math.Max(area.X, area.Right - size.Width));
        var y = Math.Clamp(Position.Y, area.Y, Math.Max(area.Y, area.Bottom - size.Height));
        if (x != Position.X || y != Position.Y) Position = new PixelPoint(x, y);
    }

    /// `at`: where to open, in screen pixels (null: centred on `owner`).
    public static Task<string?> Ask(Window owner, PixelPoint? at, int number, string current) =>
        new SpeakerNameWindow(at, number, current, isNew: false, darkOverride: owner is LivePanel).Ask(owner);

    public static Task<string?> AskNew(Window owner, PixelPoint? at) =>
        new SpeakerNameWindow(at, 0, "", isNew: true, darkOverride: owner is LivePanel).Ask(owner);

    public static Window ForSnapshot(int number, string current) =>
        new SpeakerNameWindow(null, number, current, isNew: false, darkOverride: false);

    private SpeakerNameWindow(PixelPoint? at, int number, string current, bool isNew, bool darkOverride)
    {
        if (darkOverride) RequestedThemeVariant = ThemeVariant.Dark;
        if (at is { } p)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(p.X - 26, p.Y - 16);
        }
        var body = new StackPanel { Width = 280 };
        body.Children.Add(UiText.Bind(new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold },
            (TextBlock.TextProperty, () => isNew ? L.T("新建发言人") : L.F("给「发言人 {0}」起个名字", number))));
        var box = UiText.Bind(new TextBox { Text = current, FontSize = 14, Margin = new Thickness(0, 10, 0, 0) },
            (TextBox.PlaceholderTextProperty, () => L.T("例如：张三、Daniel")));
        body.Children.Add(box);
        body.Children.Add(Note(() => isNew ? L.T("输入新发言人的名字，这句会归到 TA 名下。") : L.T("这场会议里这个人说的话都会显示这个名字，纪要里也会用它。"), 6));
        var buttons = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        var ok = Btn(() => L.T("保存"), "primary", () => Finish((box.Text ?? "").Trim()));
        ok.Padding = new Thickness(16, 4);
        ok.IsDefault = true;
        var cancel = CancelButton();
        cancel.Margin = new Thickness(0, 0, 8, 0);
        cancel.Padding = new Thickness(14, 4);
        DockPanel.SetDock(ok, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        if (current.Length > 0)
        {
            var reset = Btn(() => L.F("恢复为发言人 {0}", number), "ghost", () => Finish(""));
            reset.Classes.Add("muted");
            reset.Margin = new Thickness(-6, 0, 0, 0);
            DockPanel.SetDock(reset, Dock.Left);
            buttons.Children.Add(reset);
        }
        body.Children.Add(buttons);
        SetBody(body, 16);
        Opened += (_, _) =>
        {
            // Off a real desktop (snapshots) there is no app to bring forward and nothing to leave.
            if (TryGetPlatformHandle() is { HandleDescriptor: "NSWindow" })
            {
                KeepOnScreen();
                // Opened from the live panel, the app isn't active: the card takes the keyboard anyway.
                MacWindows.ActivateApp();
                Activate();
                // A click elsewhere puts it away, as on Windows.
                Deactivated += (_, _) => { if (IsVisible) Finish(default); };
            }
            box.Focus();
            box.SelectAll();
        };
    }
}

/// The menu on a transcript line's speaker: move the line to another speaker, to 我, to a new
/// speaker, or rename the voice (records window and live panel).
public static class LineSpeakerMenu
{
    public static void Open(Control anchor, Window owner, MacAppModel model, string sessionId, LineVM vm, Action onChanged)
    {
        if (model.Store.Snapshot(sessionId) is not { } session) return;
        var voices = SpeakerLabels.VoiceNumbers(session);
        var names = SpeakerLabels.Names(session);
        var mode = model.SpeakerDisplayFor(session);
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = L.T("改这句的发言人为"), IsEnabled = false });
        void Moved(bool ok)
        {
            if (!ok) return;
            onChanged();
            model.Say(L.T("已修正这句的发言人"));
        }
        foreach (var (voiceId, number) in voices.OrderBy(kv => kv.Value))
        {
            var label = SpeakerLabels.Format(number, names.GetValueOrDefault(number), mode, num => L.F("发言人 {0}", num));
            var current = !vm.IsMe && vm.Voice == voiceId;
            var item = new MenuItem { Header = current ? $"✓  {label}" : label, FontWeight = current ? FontWeight.SemiBold : FontWeight.Normal };
            var v = voiceId;
            item.Click += (_, _) => Moved(model.ReassignLineSpeaker(sessionId, vm.Id, "them", v));
            menu.Items.Add(item);
        }
        var me = new MenuItem { Header = vm.IsMe ? $"✓  {L.T("我")}" : L.T("我"), FontWeight = vm.IsMe ? FontWeight.SemiBold : FontWeight.Normal };
        me.Click += (_, _) => Moved(model.ReassignLineSpeaker(sessionId, vm.Id, "me", null));
        menu.Items.Add(me);
        menu.Items.Add(new Separator());
        var fresh = new MenuItem { Header = L.T("＋ 设为新发言人…") };
        fresh.Click += async (_, _) =>
        {
            var name = await SpeakerNameWindow.AskNew(owner, Under(anchor));
            if (!string.IsNullOrWhiteSpace(name)) Moved(model.ReassignLineSpeaker(sessionId, vm.Id, "them", null, name));
        };
        menu.Items.Add(fresh);
        if (vm.Renamable && vm.Voice is { } voice && vm.Number is { } num)
        {
            var rename = new MenuItem { Header = L.F("重命名「{0}」…", vm.Who) };
            rename.Click += async (_, _) =>
            {
                if (await SpeakerNameWindow.Ask(owner, Under(anchor), num, vm.RawName ?? "") is not { } name) return;
                model.RenameVoice(sessionId, voice, name);
                onChanged();
            };
            menu.Items.Add(rename);
        }
        var choices = SpeakerMergeWindow.Choices(session, mode);
        if (!vm.IsMe && choices.Length > 1 && choices.FirstOrDefault(c => c.Voice == vm.Voice) is { } from)
        {
            var mergeItem = new MenuItem { Header = L.T("并入其他发言人…") };
            mergeItem.Click += async (_, _) =>
            {
                var live = model.Store.LiveId == sessionId;
                if (await SpeakerMergeWindow.Ask(owner, from, choices.Where(c => c.Voice != from.Voice), live) is not { } into) return;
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
            var undoItem = new MenuItem { Header = L.T("撤销合并发言人") };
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
        menu.Open(anchor);
    }

    private static PixelPoint? Under(Control anchor) => anchor.PointToScreen(new Point(0, anchor.Bounds.Height + 2));
}
