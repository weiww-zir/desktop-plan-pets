using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Xiaohei
{
    internal static class NestedSubtaskCheck
    {
        private static readonly DateTime Today = new DateTime(2026, 12, 1, 10, 0, 0);
        private const string Leaf = "核对大量样例和每一项回归结果并整理反馈";

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T && ((T)child).IsVisible) yield return (T)child;
                foreach (var descendant in Find<T>(child)) yield return descendant;
            }
        }

        private static T Named<T>(Window planner, string name) where T : FrameworkElement
        {
            return Find<T>(planner).Single(x => AutomationProperties.GetName(x) == name ||
                (x is ContentControl && (x as ContentControl).Content as string == name));
        }

        private static void Click(Window planner, string name)
        {
            var button = Named<Button>(planner, name);
            Require(button.IsEnabled, "Button is disabled: " + name);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            planner.UpdateLayout();
        }

        private static ContextMenu OpenStepMenu(Planner planner, string title, int occurrence = 0)
        {
            var trigger = Find<Button>(planner).Where(b => AutomationProperties.GetName(b) == "子任务操作：" + title)
                .ElementAt(occurrence);
            trigger.BringIntoView();
            planner.UpdateLayout();
            trigger.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var menu = trigger.ContextMenu;
            Require(menu.IsOpen && menu.Items.Cast<MenuItem>().Select(i => (string)i.Header)
                .SequenceEqual(new[] { "添加子任务", "编辑", "删除", "转为子任务" }), "Wrong subtask menu for " + title);
            return menu;
        }

        private static TextBox Begin(Planner planner, string parent, bool checkMenu = false, string focusedMenuPreview = null)
        {
            var menu = OpenStepMenu(planner, parent);
            var command = (MenuItem)menu.Items[0];
            if (checkMenu)
            {
                menu.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
                if (focusedMenuPreview != null)
                    Require(command.Focus() && command.IsKeyboardFocused, "Could not focus the add-subtask command");
                menu.UpdateLayout();
                var surface = (Border)menu.Template.FindName("MenuSurface", menu);
                Require(surface != null && surface.CornerRadius.TopLeft > 0 && surface.BorderThickness.Top > 0 &&
                    surface.Background == PetMenu.PopupFill, "All actions should share one rounded menu surface");
                double previousBottom = 0;
                foreach (MenuItem item in menu.Items)
                {
                    var row = (Border)item.Template.FindName("Row", item);
                    var header = Find<ContentPresenter>(row).Single();
                    header.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    double top = row.TranslatePoint(new Point(), menu).Y;
                    Require(item.FocusVisualStyle == null && row.BorderThickness == new Thickness(0) &&
                        top >= previousBottom - 1 && top + row.ActualHeight <= menu.ActualHeight + 1 &&
                        header.ActualWidth >= header.DesiredSize.Width - 1 && header.ActualHeight >= header.DesiredSize.Height - 1,
                        "Menu action overlaps or clips its title: " + item.Header);
                    previousBottom = top + row.ActualHeight;
                }
                if (focusedMenuPreview != null)
                {
                    var row = (Border)command.Template.FindName("Row", command);
                    var fill = row.Background as SolidColorBrush;
                    Require(fill != null && fill.Color.G < ((SolidColorBrush)surface.Background).Color.G,
                        "Keyboard focus should darken the action row");
                    SavePreview(menu, focusedMenuPreview);
                }
            }
            command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            planner.UpdateLayout();
            Require(planner.OwnedWindows.Count == 0, "Nested draft must stay inline");
            return Named<TextBox>(planner, "子任务名称");
        }

        private static void Add(Planner planner, string parent, string child)
        {
            Begin(planner, parent).Text = child;
            Click(planner, "保存子任务");
        }

        private static void Delete(Planner planner, string title, bool hasChildren, bool confirm,
            int occurrence = 0, bool expectSaveError = false)
        {
            var menu = OpenStepMenu(planner, title, occurrence);
            var command = menu.Items.Cast<MenuItem>().Single(i => (string)i.Header == "删除");
            bool sawPrompt = false, sawSaveError = false;
            planner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
            {
                var prompt = planner.OwnedWindows.OfType<Window>().Single();
                string question = hasChildren ? "删除这项子任务和所有下级子任务？" : "删除这项子任务？";
                sawPrompt = prompt.Title == "删除子任务" && Find<TextBlock>(prompt).Any(t => t.Text == question);
                if (expectSaveError)
                    planner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
                    {
                        var error = planner.OwnedWindows.OfType<Window>().Single();
                        sawSaveError = Find<TextBlock>(error).Any(t => t.Text.StartsWith("保存失败"));
                        error.Close();
                    }));
                Find<Button>(prompt).Single(b => AutomationProperties.GetAutomationId(b) ==
                    (confirm ? "ConfirmYes" : "ConfirmNo")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }));
            command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            planner.UpdateLayout();
            Require(sawPrompt && sawSaveError == expectSaveError && !menu.IsOpen, "Incorrect deletion flow for " + title);
        }

        private static void Toggle(Planner planner, string name, bool done)
        {
            var box = Named<CheckBox>(planner, name);
            box.IsChecked = done;
            box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            planner.UpdateLayout();
        }

        private static void DialogCommand(Planner planner, ContextMenu menu, string command, string caption,
            Action<Window> interact)
        {
            planner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
            {
                var dialog = planner.OwnedWindows.Cast<Window>().Single(w => w.IsVisible);
                Require(dialog.Title == caption, "Unexpected dialog for " + command);
                interact(dialog);
            }));
            menu.Items.Cast<MenuItem>().Single(i => (string)i.Header == command)
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            planner.UpdateLayout();
            Require(!menu.IsOpen && planner.OwnedWindows.Count == 0, command + " did not close its dialog");
        }

        private static void CheckEditAndMove(Planner planner, Store store, TaskItem task, string dir)
        {
            var branch = task.Steps[0];
            var originalChildren = branch.Children.ToArray();
            bool originalDone = branch.Done;
            DialogCommand(planner, OpenStepMenu(planner, branch.Title), "编辑", "编辑子任务", dialog =>
            {
                var name = Named<TextBox>(dialog, "子任务名称");
                Require(name.Text == branch.Title && Find<TextBox>(dialog).Count() == 1, "Wrong subtask edit fields");
                name.Text = "接口回归";
                Click(dialog, "保存");
            });
            Require(branch.Title == "接口回归" && branch.Done == originalDone &&
                branch.Children.SequenceEqual(originalChildren), "Edit must preserve progress and descendants");
            var target = store.Tasks.Single(t => t.IsLongTerm);
            foreach (bool confirm in new[] { false, true })
            {
                DialogCommand(planner, OpenStepMenu(planner, branch.Title), "转为子任务", "转为子任务", dialog =>
                {
                    var list = Named<ListBox>(dialog, "选择父任务");
                    var filter = Named<TextBox>(dialog, "搜索父任务");
                    var choices = list.Items.Cast<TaskParentChoice>().ToArray();
                    Require(!choices.Any(c => c.Task == task && (c.Path.Length == 0 || c.Path.Contains(branch))),
                        "Current parent, moving step or a descendant was offered");
                    filter.Text = "这里没有匹配的任务";
                    Require(list.Items.IsEmpty && !Named<Button>(dialog, "移动").IsEnabled, "Empty search allowed a move");
                    filter.Clear();
                    Require(list.Items.Cast<TaskParentChoice>().SequenceEqual(choices), "Clearing search lost parent choices");
                    filter.Text = target.Title;
                    list.SelectedItem = list.Items.Cast<TaskParentChoice>().Single(c => c.Task == target && c.Path.Length == 0);
                    Click(dialog, confirm ? "移动" : "取消");
                });
                if (!confirm)
                    Require(task.Steps.Contains(branch) && target.Steps.Count == 0, "Cancel moved the subtask");
            }
            var saved = new Store(dir, () => Today);
            var moved = saved.Tasks.Single(t => t.IsLongTerm).Steps.Single();
            Require(task.Steps.Count == 1 && target.Steps.Single() == branch && branch.Children.SequenceEqual(originalChildren) &&
                moved.Title == "接口回归" && moved.Done == originalDone && moved.Children.Single().Title == originalChildren[0].Title,
                "Move did not preserve the renamed subtree in the new parent's task");
        }

        private static Rect Bounds(FrameworkElement control, Planner planner)
        {
            return new Rect(control.TranslatePoint(new Point(), planner), control.RenderSize);
        }

        private static void CheckLayout(Planner planner, string title, bool root = false)
        {
            var check = Bounds(Named<CheckBox>(planner, (root ? "完成任务：" : "完成子任务：") + title), planner);
            var label = Bounds(Find<TextBlock>(planner).Single(x => x.Text == title), planner);
            var more = Bounds(Named<Button>(planner, (root ? "任务操作：" : "子任务操作：") + title), planner);
            Require(check.Right <= label.Left + 1 && label.Width > 30 && label.Right <= more.Left + 1 &&
                more.Right <= planner.ActualWidth && Math.Abs(label.Top + label.Height / 2 - more.Top - more.Height / 2) < 3,
                "Overlapping or misaligned step controls in a 300 DIP window: " + title);
        }

        private static Rect GlyphBounds(CheckBox check, string partName)
        {
            var part = (FrameworkElement)check.Template.FindName(partName, check);
            Require(part.IsVisible, "Checked glyph is hidden: " + partName);
            return part.TransformToAncestor(check).TransformBounds(new Rect(part.RenderSize));
        }

        private static void CheckDepthSizes(Planner planner)
        {
            string[] titles = { "发布验证", "回归测试", "检查接口", Leaf, "复查数值", "核对单位" };
            double[] sizes = { 18, 15, 13, 12, 11, 11 };
            double previousTick = 0;
            for (int depth = 0; depth < titles.Length; depth++)
            {
                var check = Named<CheckBox>(planner, (depth == 0 ? "完成任务：" : "完成子任务：") + titles[depth]);
                var box = GlyphBounds(check, "box");
                var tick = GlyphBounds(check, "tick");
                Require(Math.Abs(box.Width - sizes[depth]) < 0.1 && Math.Abs(box.Height - sizes[depth]) < 0.1 &&
                    box.Contains(tick) && tick.Width >= 5 && (depth == 0 || (depth < 5 ? tick.Width < previousTick :
                    Math.Abs(tick.Width - previousTick) < 0.1)), "Incorrect box or checkmark size at depth " + depth);
                Require(check.ActualWidth >= 26.5 && check.ActualHeight >= 27.5 &&
                    check.InputHitTest(new Point(1, 1)) != null && check.InputHitTest(new Point(26, 27)) != null,
                    "Shrinking the glyph reduced its click target at depth " + depth + ": " + check.RenderSize);
                CheckLayout(planner, titles[depth], depth == 0);
                previousTick = tick.Width;
            }
        }

        private static void SavePreview(FrameworkElement page, string path)
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(page.ActualWidth * 1.5),
                (int)Math.Ceiling(page.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
            bitmap.Render(page);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output = File.Create(path)) encoder.Save(output);
        }

        [STAThread]
        private static int Main(string[] args)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var dir = Path.Combine("work", "nested-ui-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new Store(dir, () => Today) { CalendarCollapsed = true, LongTermListCollapsed = false };
                var task = new TaskItem { Id = "day", Day = "2026-12-01", Title = "发布验证", Notes = "回归测试\n验收" };
                store.Tasks.Add(task);
                store.Tasks.Add(new TaskItem { Id = "long", IsLongTerm = true, Title = "长期研究", Notes = "资料分析" });
                store.Save();
                var planner = new Planner(store) { Width = 300, Height = 600, ShowInTaskbar = false };
                planner.Show(); planner.UpdateLayout();

                var draft = Begin(planner, "回归测试", true, args.Length > 1 ? args[1] : null);
                var first = Named<CheckBox>(planner, "完成子任务：回归测试");
                var sibling = Named<CheckBox>(planner, "完成子任务：验收");
                Require(Bounds(first, planner).Bottom <= Bounds(draft, planner).Top + 1 &&
                    Bounds(draft, planner).Bottom <= Bounds(sibling, planner).Top + 1, "Editor is outside its parent's subtree");
                draft.Text = "检查接口";
                planner.RefreshSchedule(Today);
                Require(Named<TextBox>(planner, "子任务名称").Text == "检查接口", "A schedule refresh lost the nested draft");
                var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(draft),
                    Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                draft.RaiseEvent(enter);
                planner.UpdateLayout();
                Require(enter.Handled, "Enter should save the inline nested task");
                Add(planner, "检查接口", Leaf);
                Begin(planner, Leaf).Text = "放弃这条";
                Click(planner, "取消子任务");
                CheckLayout(planner, Leaf);
                var branch = task.Steps[0];
                var leaf = branch.Children.Single().Children.Single();
                Require(leaf.Title == Leaf && leaf.Children.Count == 0 && task.Steps[1].Children.Count == 0,
                    "Wrong branch or canceled child persisted");
                Toggle(planner, "完成子任务：" + Leaf, true);
                Require(branch.Done && branch.Children[0].Done && !task.Done && !task.Steps[1].Done,
                    "Checking a leaf must update its ancestors without completing its sibling");
                Toggle(planner, "完成任务：发布验证", true);
                Require(task.Done && task.Steps[1].Done, "Root checkbox did not complete the other branch");
                var retry = Begin(planner, Leaf);
                Require(retry.AcceptsReturn, "Nested editor must accept multiline input");
                var initialHeight = retry.ActualHeight;
                string[] batch = { "复查数值", "校准", "复查曲线", "校准" };
                retry.SelectedText = "  复查数值  \r\n\t \r\n校准\n复查曲线\r校准\r\n";
                planner.RefreshSchedule(Today);
                planner.UpdateLayout();
                var batchDraft = retry.Text;
                var inputBounds = Bounds(retry, planner);
                var saveBounds = Bounds(Named<Button>(planner, "保存子任务"), planner);
                var cancelBounds = Bounds(Named<Button>(planner, "取消子任务"), planner);
                Require(inputBounds.Height > initialHeight && inputBounds.Width > 30 &&
                    inputBounds.Right <= saveBounds.Left + 1 && saveBounds.Right <= cancelBounds.Left + 1 &&
                    cancelBounds.Right <= planner.ActualWidth && leaf.Children.Count == 0,
                    "Multiline editor should preview the batch without saving or overlapping its actions");
                bool sawError = false;
                using (File.Open(Path.Combine(dir, "planner.xml"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    planner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
                    {
                        var prompt = planner.OwnedWindows.Cast<Window>().Single();
                        sawError = Find<TextBlock>(prompt).Any(t => t.Text.StartsWith("保存失败"));
                        prompt.Close();
                    }));
                    Click(planner, "保存子任务");
                }
                Require(sawError && task.Done && branch.Done && leaf.Done && leaf.Children.Count == 0 &&
                    Named<TextBox>(planner, "子任务名称").Text == batchDraft, "A failed nested save altered progress or lost its draft");
                Click(planner, "保存子任务");
                Require(leaf.Children.Select(c => c.Title).SequenceEqual(batch) && leaf.Children.All(c => !c.Done) &&
                    branch.Children.Count == 1 && task.Steps[1].Children.Count == 0,
                    "Batch import must trim titles, skip blank lines, and append each sibling exactly once in input order");
                Require(!task.Done && !branch.Done && !leaf.Done && task.Steps[1].Done,
                    "Adding below a completed leaf must reopen only its ancestor path");
                Add(planner, "资料分析", "评审方法");
                if (args.Length > 0)
                {
                    planner.Width = 356;
                    planner.UpdateLayout();
                    SavePreview((FrameworkElement)planner.Content, args[0]);
                    planner.Width = 300;
                    planner.UpdateLayout();
                }
                Click(planner, "每周汇总");
                CheckLayout(planner, "复查数值");
                Toggle(planner, "完成子任务：回归测试", true);
                Require(task.Done && leaf.Children.All(c => c.Done), "Toggling a branch must update its deepest descendants");
                Add(planner, "复查数值", "核对单位");
                var parentBox = Named<CheckBox>(planner, "完成子任务：复查数值");
                var childBox = Named<CheckBox>(planner, "完成子任务：核对单位");
                Require(Bounds(childBox, planner).Left > Bounds(parentBox, planner).Left,
                    "The fifth-level subtask must still be distinguishable from its parent");
                Toggle(planner, "完成子任务：核对单位", true);
                CheckDepthSizes(planner);
                Toggle(planner, "完成子任务：核对单位", false);
                var reloaded = new Store(dir, () => Today);
                var savedTask = reloaded.Tasks.Single(t => t.Id == "day");
                var savedBatch = savedTask.Steps[0].Children.Single().Children.Single().Children;
                Require(savedBatch.Select(c => c.Title).SequenceEqual(batch) && savedBatch.Skip(1).All(c => c.Done),
                    "Reload changed the order, duplicates or checkboxes of the batch");
                var deepest = savedBatch.First().Children.Single();
                Require(deepest.Title == "核对单位" && !deepest.Done && !savedTask.Done && savedTask.Steps[1].Done,
                    "Weekly additions or check states did not survive reload");
                Require(reloaded.Tasks.Single(t => t.IsLongTerm).Steps.Single().Children.Single().Title == "评审方法",
                    "Long-term task lost its nested branch after reload");

                var originalChildren = leaf.Children.ToArray();
                Begin(planner, "核对单位").Text = "未保存的下级草稿";
                Delete(planner, "复查数值", true, false);
                Require(leaf.Children.SequenceEqual(originalChildren) && !task.Done &&
                    Named<TextBox>(planner, "子任务名称").Text == "未保存的下级草稿", "Cancel changed a branch or its draft");
                using (File.Open(Path.Combine(dir, "planner.xml"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Delete(planner, "复查数值", true, true, expectSaveError: true);
                Require(leaf.Children.SequenceEqual(originalChildren) && !leaf.Done && !branch.Done && !task.Done &&
                    Named<TextBox>(planner, "子任务名称").Text == "未保存的下级草稿", "Failed deletion did not restore order, progress and draft");
                Delete(planner, "复查数值", true, true);
                Require(leaf.Children.SequenceEqual(originalChildren.Skip(1)) && leaf.Done && branch.Done && task.Done &&
                    !Find<TextBox>(planner).Any(b => AutomationProperties.GetName(b) == "子任务名称"),
                    "Deleting an unfinished branch must clear its draft and complete ancestors when remaining children are done");
                Delete(planner, "校准", false, true, occurrence: 1);
                Require(leaf.Children.SequenceEqual(originalChildren.Skip(1).Take(2)), "Wrong same-name sibling was removed");
                Click(planner, "日历计划");
                Delete(planner, "评审方法", false, true);
                var longParent = store.Tasks.Single(t => t.IsLongTerm).Steps.Single();
                Require(!longParent.Done && longParent.Children.Count == 0, "Deleting the last child completed its parent");
                Delete(planner, "资料分析", false, true);
                var afterDeletion = new Store(dir, () => Today);
                var remainingDay = afterDeletion.Tasks.Single(t => t.Id == "day");
                var remainingLong = afterDeletion.Tasks.Single(t => t.IsLongTerm);
                Require(remainingDay.Done && remainingDay.Steps[1].Title == "验收" && remainingDay.Steps[1].Done &&
                    remainingDay.Steps[0].Children.Single().Children.Single().Children.Select(c => c.Title)
                        .SequenceEqual(new[] { "校准", "复查曲线" }) && !remainingLong.Done && remainingLong.Steps.Count == 0,
                    "Deleted branches, sibling progress or empty-parent status did not survive reload");
                CheckEditAndMove(planner, store, task, dir);
                planner.Close();
                Console.WriteLine("Passed nested day, week, long-term, draft, checkbox, layout, deletion, editing, move, rollback and reload checks.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally { app.Shutdown(); }
        }
    }
}
