using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Xiaohei
{
    internal static class TaskOrderCheck
    {
        private static IEnumerable<FrameworkElement> Tree(DependencyObject root)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<FrameworkElement>())
            {
                if (child.Visibility != Visibility.Visible) continue;
                yield return child;
                foreach (var descendant in Tree(child)) yield return descendant;
            }
        }

        private static TaskItem Add(Store store, string title, DateTime date, bool red)
        {
            var task = new TaskItem { Id = title, Title = title, Day = date.ToString("yyyy-MM-dd") };
            task.Schedule.Alert = red;
            store.Tasks.Add(task);
            return task;
        }

        private static void Order(Planner planner, params string[] expected)
        {
            var actual = Tree(planner).OfType<Border>().Select(AutomationProperties.GetName)
                .Where(name => name.StartsWith("任务详情：")).Select(name => name.Substring(5));
            if (!actual.SequenceEqual(expected)) throw new Exception("Unexpected order: " + String.Join(", ", actual));
        }

        private static void Click(Planner planner, string name)
        {
            Tree(planner).OfType<Button>().Single(b => AutomationProperties.GetName(b) == name || (b.Content as string) == name)
                .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        private static void CheckMixedCard(string directory, DateTime day)
        {
            var store = new Store(directory, () => day);
            Add(store, "done", day, false).Done = true;
            var mixed = Add(store, "mixed", day, false);
            mixed.Done = true;
            var branch = new PlanStep { Title = "branch", Done = true };
            branch.Children.Add(new PlanStep { Title = "pending leaf" });
            mixed.Steps.Add(new PlanStep { Title = "finished sibling", Done = true });
            mixed.Steps.Add(branch);
            mixed.Steps.Add(new PlanStep { Title = "pending sibling" });
            Add(store, "pending", day, false);
            store.Save();
            store = new Store(directory, () => day);
            mixed = store.Tasks.Single(t => t.Title == "mixed");
            branch = mixed.Steps[1];
            if (!mixed.Done || !branch.Done || mixed.IsFullyChecked || branch.IsFullyChecked)
                throw new Exception("Loading a partially checked tree must preserve each checkbox.");

            var planner = new Planner(store);
            Order(planner, "mixed", "pending", "done");
            var steps = Tree(planner).OfType<CheckBox>().Select(AutomationProperties.GetName)
                .Where(name => name.StartsWith("完成子任务：")).Select(name => name.Substring(6));
            if (!steps.SequenceEqual(new[] { "branch", "pending leaf", "pending sibling", "finished sibling" }))
                throw new Exception("A checked branch with an unfinished descendant moved below its pending sibling.");
            if (!Tree(planner).OfType<TextBlock>().Any(t => t.Text == "已完成 1 / 3"))
                throw new Exception("The daily count includes a partial card.");
            var root = new PlanStep[0];
            if (!TaskHierarchy.CanReorder(store, mixed, root, day, store.Tasks[2], root, day) ||
                TaskHierarchy.CanReorder(store, mixed, root, day, store.Tasks[0], root, day) ||
                !TaskHierarchy.CanReorder(store, mixed, new[] { branch }, day, mixed, new[] { mixed.Steps[2] }, day) ||
                TaskHierarchy.CanReorder(store, mixed, new[] { branch }, day, mixed, new[] { mixed.Steps[0] }, day))
                throw new Exception("Drag groups disagree with the completion order.");
            Click(planner, "每周汇总");
            Order(planner, "mixed", "pending", "done");
            if (!Tree(planner).OfType<TextBlock>().Any(t => t.Text == "已完成 1 / 3 项"))
                throw new Exception("The weekly count includes a partial card.");
            mixed.Steps[2].Done = true;
            if (mixed.IsFullyChecked) throw new Exception("An unchecked grandchild must keep the whole card pending.");
            branch.Children[0].Done = true;
            if (!mixed.IsFullyChecked) throw new Exception("The last checked grandchild must complete this card.");
        }

        [STAThread]
        private static void Main(string[] args)
        {
            var now = new DateTime(2026, 11, 23, 9, 0, 0);
            var store = new Store(Path.Combine(args[0], Guid.NewGuid().ToString("N")), () => now);
            Add(store, "n1", now, false);
            Add(store, "r3", now.AddDays(2), true);
            Add(store, "r1", now, true);
            Add(store, "n2", now, false);
            Add(store, "r2", now, true);
            Add(store, "n3", now.AddDays(1), false);
            var planner = new Planner(store);
            Order(planner, "r1", "r2", "n1", "n2");
            Click(planner, "每周汇总");
            Order(planner, "r1", "r2", "r3", "n1", "n2", "n3");
            var dates = Tree(planner).OfType<TextBlock>().Select(x => x.Text)
                .Where(x => x.Contains("星期")).ToArray();
            var expectedDates = new[]{0, 2, 0, 1}.Select(i => now.AddDays(i).ToString("M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN")));
            if (!dates.SequenceEqual(expectedDates)) throw new Exception("Date headings: " + String.Join(", ", dates));
            var more = Tree(planner).OfType<Button>().Single(b => AutomationProperties.GetName(b) == "任务操作：r1");
            more.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            more.ContextMenu.Items.OfType<MenuItem>().Single(item => (string)item.Header == "添加子任务")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var editor = Tree(planner).OfType<TextBox>().Single();
            editor.Text = "unfinished";
            var check = Tree(planner).OfType<CheckBox>().Single(b => AutomationProperties.GetName(b) == "完成任务：r1");
            check.IsChecked = true;
            check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Order(planner, "r2", "r3", "n1", "n2", "n3", "r1");
            if (Tree(planner).OfType<TextBox>().Single() != editor || editor.Text != "unfinished")
                throw new Exception("Reordering replaced the active inline draft");
            Click(planner, "取消子任务");
            Click(planner, "日历计划");
            Order(planner, "r2", "n1", "n2", "r1");
            now = new DateTime(2026, 11, 29, 18, 0, 0);
            var sunday = new Store(Path.Combine(args[0], Guid.NewGuid().ToString("N")), () => now);
            var ordinary = Add(sunday, "done", now, false); ordinary.Done = true;
            var carry = Add(sunday, "carry", now.AddDays(1), true); carry.Schedule.CarriedFrom = "2026-11-29";
            var weekEnd = new Planner(sunday);
            Order(weekEnd, "carry", "done");
            Click(weekEnd, "每周汇总"); Order(weekEnd, "carry", "done");
            Click(weekEnd, "下一周"); Order(weekEnd, "carry");
            CheckMixedCard(Path.Combine(args[0], Guid.NewGuid().ToString("N")), now.Date.AddHours(9));
            Console.WriteLine("Passed day/week ordering, mixed checkboxes, drag groups, counts, inline draft and Sunday/Monday carry dedup.");
        }
    }
}
