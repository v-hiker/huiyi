using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using HuiYi.Localization;

namespace HuiYi.Mac;

internal sealed record SpeakerMergePick(int Voice);

/// Modal dialog to merge one speaker's transcript lines into another speaker (the Windows app's SpeakerMergeWindow).
internal sealed class SpeakerMergeWindow : CardWindow<SpeakerMergePick>
{
    internal static SpeakerMergeChoice[] Choices(Session session, SpeakerDisplayMode displayMode) =>
        SessionStore.SpeakerMergeChoices(session, displayMode);

    internal static async Task<int?> Ask(Window owner, SpeakerMergeChoice from, IEnumerable<SpeakerMergeChoice> targets, bool live) =>
        (await new SpeakerMergeWindow(from, targets, live).Ask(owner))?.Voice;

    private SpeakerMergeWindow(SpeakerMergeChoice from, IEnumerable<SpeakerMergeChoice> targets, bool live)
    {
        UiText.Set(this, TitleProperty, () => L.T("并入其他发言人"));

        var body = new StackPanel { Width = 396 };
        body.Children.Add(Heading(() => L.F("将「{0}」并入", from.Label)));
        body.Children.Add(Note(() => L.T(live
            ? "将移动该发言人的全部逐字稿。会议中做的合并无法撤销。"
            : "将移动该发言人的全部逐字稿。可在发言人菜单撤销一次；后续改动可能使撤销失效。"), top: 6, bottom: 14));

        var list = new ListBox
        {
            Background = Palette.Surface,
            BorderBrush = Palette.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            MaxHeight = 320,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        UiText.Set(list, AutomationProperties.NameProperty, () => L.T("并入其他发言人"));

        foreach (var target in targets)
        {
            var captured = target;
            var row = new StackPanel { Margin = new Thickness(4, 3) };
            row.Children.Add(UiText.Bind(new TextBlock
            {
                Foreground = Palette.Ink,
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            }, (TextBlock.TextProperty, () => captured.Label)));
            row.Children.Add(UiText.Bind(new TextBlock
            {
                Foreground = Palette.Grey,
                FontSize = 13,
                Margin = new Thickness(0, 3, 0, 0),
            }, (TextBlock.TextProperty, () => captured.Detail)));
            var item = new ListBoxItem
            {
                Content = row,
                Tag = target.Voice,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(item, $"{target.Label} · {target.Detail}");
            list.Items.Add(item);
        }

        var merge = Btn(() => L.T("合并"), "primary", () =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: int voice })
                Finish(new SpeakerMergePick(voice));
        });
        merge.IsEnabled = false;
        list.SelectionChanged += (_, _) => merge.IsEnabled = list.SelectedItem != null;

        body.Children.Add(list);
        body.Children.Add(Buttons(CancelButton(), merge));
        SetBody(body);

        Opened += (_, _) =>
        {
            if (TryGetPlatformHandle() is { HandleDescriptor: "NSWindow" })
            {
                MacWindows.ActivateApp();
                Activate();
            }
            list.Focus();
        };
    }
}
