using HuiYi.Localization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace HuiYi.App;

/// Like the group-name dialog, this saves only on explicit confirmation and keeps validation by the field.
internal sealed class VoiceRenameWindow : Window
{
    private const string DuplicateQuestion = "已有同名声纹，合并为一人？";
    private static bool ConfirmDuplicate(Window owner) => Dialog.Confirm(owner, L.T("声纹改名"), L.T(DuplicateQuestion), L.T("合并"));
    internal static Window MergeConfirmationForSnapshot() => Dialog.ForSnapshot(L.T("声纹改名"), L.T(DuplicateQuestion), L.T("合并"), false);

    public VoiceRenameWindow(VoiceLibrary voices, VoiceProfile profile, Window owner)
    {
        Owner = owner.IsVisible ? owner : null;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.Transparent;
        Foreground = Theme.Ink;
        FontFamily = owner.FontFamily;
        UiText.Set(this, nameof(Title), () => L.T("声纹改名"));

        var body = new StackPanel { Margin = new Thickness(24, 22, 24, 22) };
        body.Children.Add(UiText.Bind(new TextBlock
        {
            FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        }, ("Text", () => L.T("声纹改名"))));
        var label = UiText.Bind(new TextBlock { FontSize = 12, Margin = new Thickness(0, 0, 0, 6) },
            ("Text", () => L.T("名称")));
        body.Children.Add(label);
        var name = new TextBox { Style = (Style)FindResource("Field"), Text = profile.Name };
        AutomationProperties.SetLabeledBy(name, label);
        body.Children.Add(name);
        var error = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(0xD5, 0x48, 0x4D)), FontSize = 13, TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0),
        };
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        body.Children.Add(error);
        name.TextChanged += (_, _) => error.Visibility = Visibility.Collapsed;
        body.Children.Add(UiText.Bind(new TextBlock
        {
            FontSize = 13, Foreground = Theme.Grey, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
        }, ("Text", () => L.T("新会议识别此声纹时使用新名称，历史会议不变。"))));

        var cancel = UiText.Bind(new Button
        {
            IsCancel = true, Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 0, 8, 0),
        }, ("Content", () => L.T("取消")));
        cancel.Click += (_, _) => Close();
        var save = UiText.Bind(new Button { IsDefault = true, Style = (Style)FindResource("PrimaryBtn") },
            ("Content", () => L.T("保存")));
        save.Click += (_, _) =>
        {
            var result = voices.RenameWithResult(profile.Id, name.Text, out var duplicateId);
            if (result == VoiceRenameResult.DuplicateName && duplicateId != null)
            {
                if (!ConfirmDuplicate(this))
                {
                    name.Focus();
                    return;
                }
                result = voices.Merge(profile.Id, duplicateId) ? VoiceRenameResult.Saved : VoiceRenameResult.SaveFailed;
            }
            if (result == VoiceRenameResult.Saved)
            {
                DialogResult = true;
                return;
            }
            var message = result switch
            {
                VoiceRenameResult.EmptyName => "请输入声纹名称。",
                VoiceRenameResult.NotFound => "此声纹已不存在，请返回声纹库。",
                _ => "保存失败，请检查数据目录的写入权限后重试。",
            };
            UiText.Set(error, "Text", () => L.T(message));
            error.Visibility = Visibility.Visible;
            name.Focus();
            if (UIElementAutomationPeer.FromElement(error) is { } peer) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        };
        body.Children.Add(new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0),
            Children = { cancel, save },
        });

        Content = new Border
        {
            Child = new Border
            {
                Width = 360, Background = Theme.Surface, BorderBrush = Theme.Line,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Margin = new Thickness(12), Child = body,
                Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 3, Opacity = .16 },
            },
        };
        Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
    }
}
