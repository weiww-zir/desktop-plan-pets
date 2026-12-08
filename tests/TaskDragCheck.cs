using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Pixel = System.Drawing.Point;

namespace Xiaohei
{
    internal static class TaskDragCheck
    {
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Pixel point);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        private static IEnumerable<T> Visible<T>(DependencyObject parent) where T : FrameworkElement
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                var item = child as T;
                if (item != null && item.IsVisible) yield return item;
                foreach (var nested in Visible<T>(child)) yield return nested;
            }
        }

        private static Pixel At(FrameworkElement element, double heightFraction)
        {
            var p = element.PointToScreen(new Point(Math.Min(38, element.ActualWidth / 2),
                element.ActualHeight * heightFraction));
            return new Pixel((int)Math.Round(p.X), (int)Math.Round(p.Y));
        }

        private static async Task Gesture(Planner planner, FrameworkElement from, FrameworkElement to, double fraction,
            bool cancel = false, int holdMillis = 0)
        {
            planner.UpdateLayout();
            var window = new WindowInteropHelper(planner).Handle;
            Pixel start = At(from, .5), finish = At(to, fraction);
            string source = from is TextBlock ? ((TextBlock)from).Text : AutomationProperties.GetName(from);
            // The input sender must continue through WPF's nested OLE drag loop.
            await Task.Run(delegate
            {
                Require(WindowFromPoint(start) == window && WindowFromPoint(finish) == window,
                    "Test rows must be inside the visible test window");
                Require(GetAsyncKeyState(1) >= 0 && GetAsyncKeyState(2) >= 0, "Another pointer gesture is active");
                var original = Forms.Cursor.Position;
                var last = start;
                Forms.Cursor.Position = start;
                Thread.Sleep(55);
                Require(Forms.Cursor.Position == start && WindowFromPoint(start) == window,
                    "Start point changed for " + source + " (expected " + start + ", actual " + Forms.Cursor.Position + ")");
                mouse_event(2, 0, 0, 0, UIntPtr.Zero);
                try
                {
                    Thread.Sleep(65);
                    for (int i = 1; i <= 8; i++)
                    {
                        var next = new Pixel(start.X + (finish.X - start.X) * i / 8,
                            start.Y + (finish.Y - start.Y) * i / 8);
                        Require(Forms.Cursor.Position == last && WindowFromPoint(next) == window,
                            "Pointer left the test window or moved independently");
                        Forms.Cursor.Position = next;
                        last = next;
                        Thread.Sleep(25);
                    }
                    if (holdMillis > 0) Thread.Sleep(holdMillis);
                    if (cancel)
                    {
                        Require(GetForegroundWindow() == window, "Test planner lost focus before Escape");
                        keybd_event(0x1B, 0, 0, UIntPtr.Zero);
                        keybd_event(0x1B, 0, 2, UIntPtr.Zero);
                        Thread.Sleep(80);
                    }
                }
                finally
                {
                    mouse_event(4, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(80);
                    if (Forms.Cursor.Position == last) Forms.Cursor.Position = original;
                }
            });
            await Task.Delay(80);
        }

        private static TextBlock Title(Planner planner, string name)
        {
            return Visible<TextBlock>(planner).Single(t => t.Text == name);
        }

        private static bool AppearsBefore(Planner planner, string first, string second)
        {
            return Title(planner, first).TranslatePoint(new Point(), planner).Y <
                Title(planner, second).TranslatePoint(new Point(), planner).Y;
        }

        private static Task ClickCheck(Planner planner, string name)
        {
            var check = Visible<CheckBox>(planner).Single(c => AutomationProperties.GetName(c) == name);
            return Gesture(planner, check, check, .5);
        }

        private static async Task Exercise(Planner planner, Store store, string folder, DateTime day)
        {
            planner.Activate();
            await Task.Delay(250);
            var parent = store.Tasks.Single(t => t.Id == "a");
            var first = parent.Steps[0];
            await Gesture(planner, Title(planner, "乙任务"), Title(planner, "甲任务"), .12);
            Require(planner.OwnedWindows.Count == 0 && AppearsBefore(planner, "逾期任务", "乙任务") &&
                AppearsBefore(planner, "乙任务", "甲任务"),
                "Dragging a root title upwards did not reorder it or opened its editor");

            await Gesture(planner, Title(planner, "甲步骤"), Title(planner, "乙步骤"), .9);
            Require(parent.Steps[1] == first && first.Children.Single().Title == "孙步骤",
                "Dragging a nested title downwards must move its whole subtree");

            await Gesture(planner, Title(planner, "甲任务"), Title(planner, "乙任务"), .12, true);
            Require(planner.IsVisible && AppearsBefore(planner, "乙任务", "甲任务"), "Escape closed the planner or kept the drop");
            var red = store.Tasks.Single(t => t.Id == "red");
            string redDay = red.Day;
            await Gesture(planner, Title(planner, "甲任务"), Title(planner, "逾期任务"), .1);
            Require(AppearsBefore(planner, "甲任务", "逾期任务") && store.IsAlert(red) && red.Day == redDay &&
                planner.OwnedWindows.Count == 0, "A normal task must move above an alert without changing that alert");
            var title = Title(planner, "甲任务");
            await Gesture(planner, title, title, .5);
            var editor = planner.OwnedWindows.Cast<Window>().Single(w => w.Title == "编辑任务");
            editor.Close();

            await ClickCheck(planner, "完成任务：甲任务");
            Require(parent.Done && AppearsBefore(planner, "乙任务", "甲任务"),
                "A completed task with manual priority did not move below unfinished tasks");
            await ClickCheck(planner, "完成任务：甲任务");
            Require(!parent.Done && AppearsBefore(planner, "甲任务", "逾期任务"),
                "Unchecking the task failed to restore its unfinished placement");
            var otherTitle = Title(planner, "乙任务");
            await ClickCheck(planner, "完成子任务：乙步骤");
            Require(parent.Steps[0].Done && !parent.Done && !first.Done &&
                AppearsBefore(planner, "甲步骤", "乙步骤") && AppearsBefore(planner, "乙步骤", "逾期任务") &&
                AppearsBefore(planner, "逾期任务", "乙任务"),
                "Checking one sibling should move it down within its card and preserve the order of the cards");
            Require(ReferenceEquals(otherTitle, Title(planner, "乙任务")),
                "Checking part of a card should leave unrelated cards mounted");
            await ClickCheck(planner, "完成子任务：孙步骤");
            Require(parent.Done && first.Done && first.Children.Single().Done &&
                AppearsBefore(planner, "逾期任务", "乙任务") && AppearsBefore(planner, "乙任务", "甲任务") &&
                AppearsBefore(planner, "甲任务", "乙步骤") && AppearsBefore(planner, "乙步骤", "甲步骤") &&
                AppearsBefore(planner, "甲步骤", "孙步骤"),
                "Checking the last leaf should complete its ancestors and move the entire card below unfinished cards");
            await ClickCheck(planner, "完成子任务：孙步骤");
            Require(!parent.Done && !first.Done && !first.Children.Single().Done && parent.Steps[0].Done &&
                AppearsBefore(planner, "甲任务", "甲步骤") && AppearsBefore(planner, "孙步骤", "乙步骤") &&
                AppearsBefore(planner, "乙步骤", "逾期任务"),
                "Reopening a leaf should restore the card's unfinished position and keep the completed sibling in its card");
            planner.Close();
            var saved = new Store(folder, () => day);
            var savedParent = saved.Tasks.Single(t => t.Id == "a");
            Require(savedParent.Steps.Select(s => s.Title).SequenceEqual(new[] { "乙步骤", "甲步骤" }) &&
                !savedParent.Done && savedParent.Steps[0].Done && !savedParent.Steps[1].Done &&
                !savedParent.Steps[1].Children.Single().Done, "Saved step order or check state changed after reopening");
            for (int i = 0; i < 25; i++)
                saved.Tasks.Add(new TaskItem { Id = "extra" + i, Title = "滚动测试" + i, Day = redDay });
            var reopened = new Planner(saved) { Topmost = true, Height = 500, Width = 372,
                WindowStartupLocation = WindowStartupLocation.CenterScreen };
            reopened.Show();
            reopened.Activate();
            await Task.Delay(200);
            Require(AppearsBefore(reopened, "甲任务", "甲步骤") && AppearsBefore(reopened, "甲步骤", "孙步骤") &&
                AppearsBefore(reopened, "孙步骤", "乙步骤") && AppearsBefore(reopened, "乙步骤", "逾期任务") &&
                AppearsBefore(reopened, "逾期任务", "乙任务"), "Manual placement did not survive reopening the planner");
            var scroll = Visible<ScrollViewer>(reopened).Single(v => AutomationProperties.GetName(v) == "任务清单");
            Require(scroll.ScrollableHeight > 100 && scroll.VerticalOffset < 1, "Long test list was not initially at the top");
            await Gesture(reopened, Title(reopened, "甲任务"), scroll, .985, true, 650);
            Require(scroll.VerticalOffset > 42 && reopened.IsVisible, "Holding a drag at the bottom edge should scroll the list");
            reopened.Close();
        }

        [STAThread]
        private static int Main()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var day = new DateTime(2026, 12, 8, 10, 0, 0);
            string folder = Path.Combine("work", "drag-check-" + Guid.NewGuid().ToString("N"));
            var store = new Store(folder, () => day) { CalendarCollapsed = true };
            var red = new TaskItem { Id = "red", Title = "逾期任务", Day = "2026-12-07" };
            var parent = new TaskItem { Id = "a", Title = "甲任务", Day = "2026-12-08", Notes = "甲步骤\n乙步骤" };
            parent.Steps[0].Children.Add(new PlanStep { Title = "孙步骤" });
            store.Tasks.AddRange(new[] { red, parent, new TaskItem { Id = "b", Title = "乙任务", Day = "2026-12-08" } });
            store.Save();
            var planner = new Planner(store) { WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Width = 372, Height = Math.Min(600, SystemParameters.WorkArea.Height - 20), Topmost = true };
            planner.ContentRendered += async delegate
            {
                try
                {
                    await Exercise(planner, store, folder, day);
                    Console.WriteLine("Passed native drag, manual priority, within-card checkbox sorting, whole-card completion, reopening and edge scrolling.");
                    app.Shutdown(0);
                }
                catch (Exception problem) { Console.Error.WriteLine(problem); app.Shutdown(1); }
            };
            return app.Run(planner);
        }
    }
}
