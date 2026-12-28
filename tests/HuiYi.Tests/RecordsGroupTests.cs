#if WINDOWS
using HuiYi.App;
using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace HuiYi.Tests;

[Collection("AI key store")] // The preview model uses the process-wide data paths.
public sealed class RecordsGroupTests
{
    [WindowsFact]
    public async Task RecordsRestoreFoldsAndSortGroupsInTheListAndPickers()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { VerifyRecordsGroups(); done.SetResult(); }
            catch (Exception error) { done.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static void VerifyRecordsGroups()
    {
        var root = Path.Combine(Path.GetTempPath(), $"huiyi-records-groups-{Guid.NewGuid():N}");
        var originalRoaming = Paths.Roaming;
        var originalLocal = Paths.Local;
        var originalLanguage = L.Language;
        Paths.Roaming = Path.Combine(root, "roaming");
        Paths.Local = Path.Combine(root, "local");
        App.App? app = null;
        MainWindow? main = null;
        AppModel? model = null;
        try
        {
            // WPF posts Startup from the Application constructor. Test the real window and
            // resources without running the tray, updater or audio startup on this dispatcher.
            var hooks = Dispatcher.CurrentDispatcher.Hooks;
            DispatcherOperation? startup = null;
            void CaptureStartup(object? sender, DispatcherHookEventArgs args) => startup ??= args.Operation;
            hooks.OperationPosted += CaptureStartup;
            try { app = new App.App(); }
            finally { hooks.OperationPosted -= CaptureStartup; }
            Assert.True(startup?.Abort());
            app.InitializeComponent();
            model = new AppModel(preview: true);
            var store = model.Store;
            var later = DateTime.UtcNow.AddDays(-1);
            var zulu = store.CreateGroup("Zulu");
            var alpha = store.CreateGroup("alpha");
            var chongqing = store.CreateGroup("重庆");
            var review = AddMeeting(chongqing.Id, "唯一搜索词：复盘", later);
            var earlier = AddMeeting(alpha.Id, "例会", later.AddDays(-1));
            AddMeeting(null, "单独的会议", later.AddDays(-2));
            store.SetArchived(AddMeeting(alpha.Id, "已归档会议", later.AddHours(1)), true);

            string AddMeeting(string? groupId, string title, DateTime startedAt)
            {
                var id = store.Import(new Session { Title = title, Renamed = true, StartedAt = startedAt,
                    EndedAt = startedAt.AddMinutes(5), Lines = [new() { Src = title }] });
                if (groupId != null) store.MoveToGroup(id, groupId);
                return id;
            }

            main = new MainWindow(model) { ShowActivated = false, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000 };
            main.Show();
            Layout();
            SessionGroupNode[] Groups() => main.SessionList.Items.OfType<SessionGroupNode>().ToArray();
            SessionGroupNode Group(string id) => Assert.Single(Groups(), group => group.Id == id);
            TreeViewItem Container(SessionGroupNode group) =>
                Assert.IsType<TreeViewItem>(main.SessionList.ItemContainerGenerator.ContainerFromItem(group));
            void Layout()
            {
                main.UpdateLayout();
                main.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }

            Assert.Equal(["", chongqing.Id, alpha.Id, zulu.Id], Groups().Select(group => group.Id));
            Assert.All(Groups(), group => Assert.False(Container(group).IsExpanded));
            Assert.Equal("唯一搜索词：复盘", main.TitleBox.Text);

            var alphaContainer = Container(Group(alpha.Id));
            var expander = Assert.IsType<ToggleButton>(alphaContainer.Template.FindName("expander", alphaContainer));
            expander.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            Assert.True(Group(alpha.Id).IsExpanded);

            main.SearchBox.Text = "唯一搜索词";
            var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(main.SearchBox), 0, Key.Enter)
                { RoutedEvent = Keyboard.KeyDownEvent };
            main.SearchBox.RaiseEvent(enter);
            Layout();
            Assert.Equal(chongqing.Id, Assert.Single(Groups(), group => Container(group).IsExpanded).Id);
            Assert.Equal(review, Assert.Single(Group(chongqing.Id).Children).Id);

            main.SearchBox.Clear();
            var newGroup = store.CreateGroup("空分组");
            // Whitespace has the same empty query and forces a refresh as soon as the text changes.
            main.SearchBox.Text = " ";
            Layout();
            Assert.Equal(alpha.Id, Assert.Single(Groups(), group => Container(group).IsExpanded).Id);
            Assert.False(Group(newGroup.Id).IsExpanded);

            var scopes = Assert.IsType<UniformGrid>(main.ActiveScope.Parent).Children.OfType<RadioButton>();
            Assert.Single(scopes, scope => Equals(scope.Tag, "1")).IsChecked = true;
            Assert.Equal(["", alpha.Id, chongqing.Id, zulu.Id, newGroup.Id], Groups().Select(group => group.Id));
            Assert.True(Group(alpha.Id).IsExpanded);

            var live = store.Begin(chongqing.Id);
            main.SearchBox.Clear();
            Layout();
            Assert.True(Container(Group(chongqing.Id)).IsExpanded);
            Assert.True(Assert.Single(Group(chongqing.Id).Children, row => row.Id == live.Id).IsSelected);
            store.End();
            main.SearchBox.Text = " ";
            store.DeleteGroup(newGroup.Id);
            main.SearchBox.Clear();
            Layout();

            var expected = new[] { L.T("未分组"), "alpha", "重庆", "Zulu" };
            Assert.Equal(expected, main.ListenProjectBox.Items.OfType<ComboBoxItem>().Select(item => (string)item.Content));
            var row = Assert.Single(Group(chongqing.Id).Children, row => row.Id == review);
            AssertMenuOrder(row, batch: false);
            var earlierRow = Assert.Single(Group(alpha.Id).Children, row => row.Id == earlier);
            // Don't implicitly pick up the single meeting open in the details.

            foreach (var group in Groups()) group.IsExpanded = false;
            Assert.True(main.ApplyMeetingSelection(row, ModifierKeys.Control));
            Assert.True(main.ApplyMeetingSelection(earlierRow, ModifierKeys.Control));
            AssertMenuOrder(row, batch: true);

            void AssertMenuOrder(SessionRow target, bool batch)
            {
                var menu = new ContextMenu();
                Assert.True(main.PopulateTreeMenu(menu, target));
                if (batch) Assert.Equal(L.F("已选 {0} 场", 2), Assert.IsType<MenuItem>(menu.Items[0]).Header);
                var move = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, L.T("移动到分组")));
                Assert.Equal(expected, move.Items.OfType<MenuItem>().Skip(1)
                    .Select(item => item.Header is TextBlock text ? text.Text : (string)item.Header));
            }
        }
        finally
        {
            main?.Close();
            model?.Sync.Dispose();
            app?.Shutdown();
            Paths.Roaming = originalRoaming;
            Paths.Local = originalLocal;
            L.SetLanguage(originalLanguage);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
#endif
