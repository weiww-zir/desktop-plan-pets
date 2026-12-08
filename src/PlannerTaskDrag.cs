using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Xiaohei
{
    internal sealed partial class Planner
    {
        private sealed class TaskDragRow
        {
            internal FrameworkElement Header;
            internal TaskItem Task;
            internal PlanStep[] Path;
            internal DateTime Day;
        }

        private sealed class TaskDropSlot
        {
            internal TaskDragRow Row;
            internal Rect Bounds;
            internal double HeaderMiddle;
        }

        private sealed class TaskCard : Border
        {
            internal readonly List<TaskDragRow> DragRows = new List<TaskDragRow>();
        }

        private void EnableTaskDrag(TaskCard card, FrameworkElement title, FrameworkElement dropRow, TaskItem task,
            PlanStep[] path, DateTime displayDay)
        {
            var row = new TaskDragRow { Header = dropRow, Task = task, Path = path, Day = displayDay };
            card.DragRows.Add(row);
            Point? pressed = null;
            title.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                pressed = e.GetPosition(this);
                // Buttons capture the pointer themselves while waiting for a normal click.
                if (!(title is ButtonBase)) title.CaptureMouse();
            };
            title.PreviewMouseLeftButtonUp += delegate
            {
                pressed = null;
                if (!(title is ButtonBase) && title.IsMouseCaptured) title.ReleaseMouseCapture();
            };
            title.LostMouseCapture += delegate { pressed = null; };
            title.PreviewMouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!pressed.HasValue || e.LeftButton != MouseButtonState.Pressed) return;
                var delta = e.GetPosition(this) - pressed.Value;
                if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                pressed = null;
                e.Handled = true;
                if (title.IsMouseCaptured) title.ReleaseMouseCapture();
                DragTask(title, row);
            };
        }

        private List<TaskDropSlot> TaskDropSlots(TaskDragRow source)
        {
            var slots = new List<TaskDropSlot>();
            var taskDragRows = sections.Children.OfType<TaskCard>().SelectMany(card => card.DragRows).ToList();
            for (int i = 0; i < taskDragRows.Count; i++)
            {
                var row = taskDragRows[i];
                if (row.Path.Length != source.Path.Length || !TaskHierarchy.CanReorder(store, source.Task,
                    source.Path, source.Day, row.Task, row.Path, row.Day, weekly)) continue;

                var header = row.Header;
                var origin = header.TranslatePoint(new Point(), sections);
                var bounds = new Rect(origin, header.RenderSize);
                if (row.Path.Length == 0)
                {
                    var card = (Border)((StackPanel)header.Parent).Parent;
                    bounds = new Rect(card.TranslatePoint(new Point(), sections), card.RenderSize);
                }
                else
                {
                    // A drop on any descendant means after this whole sibling branch.
                    while (i + 1 < taskDragRows.Count && taskDragRows[i + 1].Task == row.Task &&
                        taskDragRows[i + 1].Path.Length > row.Path.Length) i++;
                    var last = taskDragRows[i].Header;
                    bounds.Union(last.TranslatePoint(new Point(0, last.ActualHeight), sections));
                }
                slots.Add(new TaskDropSlot { Row = row, Bounds = bounds, HeaderMiddle = origin.Y + header.ActualHeight / 2 });
            }
            return slots;
        }

        private void DragTask(FrameworkElement title, TaskDragRow source)
        {
            var slots = TaskDropSlots(source);
            if (slots.Count == 0) return;
            var overlay = (Grid)Content;
            var mark = new Border { Height = 3, Background = Leaf, CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false, Visibility = Visibility.Hidden };
            overlay.Children.Add(mark);
            TaskDropSlot selectedSlot = null;
            bool after = false;
            Point? pointer = null;
            Action<Point> locate = delegate(Point position)
            {
                pointer = position;
                var point = scroll.TranslatePoint(position, sections);
                // Include the narrow space between cards so the visible gap is itself a drop target.
                selectedSlot = slots.FirstOrDefault(slot => point.X >= slot.Bounds.Left && point.X <= slot.Bounds.Right &&
                    point.Y >= slot.Bounds.Top - 3 && point.Y <= slot.Bounds.Bottom + 3);
                if (selectedSlot == null || !sections.IsAncestorOf(selectedSlot.Row.Header))
                {
                    selectedSlot = null;
                    mark.Visibility = Visibility.Hidden;
                    return;
                }
                after = point.Y >= selectedSlot.HeaderMiddle;
                var bounds = selectedSlot.Bounds;
                var edge = sections.TranslatePoint(new Point(bounds.Left, after ? bounds.Bottom : bounds.Top), scroll);
                edge.Y = Math.Max(0, Math.Min(scroll.ActualHeight - mark.Height, edge.Y - mark.Height / 2));
                var offset = scroll.TranslatePoint(edge, overlay);
                mark.Width = bounds.Width;
                mark.RenderTransform = new TranslateTransform(offset.X, offset.Y);
                mark.Visibility = Visibility.Visible;
            };
            DragEventHandler over = delegate(object sender, DragEventArgs e)
            {
                locate(e.GetPosition(scroll));
                e.Effects = selectedSlot == null ? DragDropEffects.None : DragDropEffects.Move;
                e.Handled = true;
            };
            DragEventHandler leave = delegate
            {
                pointer = null;
                selectedSlot = null;
                mark.Visibility = Visibility.Hidden;
            };
            TaskDropSlot dropped = null;
            bool dropAfter = false;
            DragEventHandler drop = delegate(object sender, DragEventArgs e)
            {
                over(sender, e);
                dropped = selectedSlot;
                dropAfter = after;
            };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
            timer.Tick += delegate
            {
                if (!pointer.HasValue) return;
                double y = pointer.Value.Y;
                double offset = y < 22 ? -14 : (y > scroll.ActualHeight - 22 ? 14 : 0);
                double next = Math.Max(0, Math.Min(scroll.ScrollableHeight, scroll.VerticalOffset + offset));
                if (next == scroll.VerticalOffset) return;
                scroll.ScrollToVerticalOffset(next);
                scroll.UpdateLayout();
                if (pointer.HasValue) locate(pointer.Value);
            };
            scroll.AllowDrop = true;
            scroll.PreviewDragEnter += over;
            scroll.PreviewDragOver += over;
            scroll.PreviewDragLeave += leave;
            scroll.PreviewDrop += drop;
            timer.Start();
            try
            {
                // Only this planner installs a drop handler, for the duration of its own drag.
                DragDrop.DoDragDrop(title, new DataObject("XiaoheiPlanner.TaskOrder", ""), DragDropEffects.Move);
            }
            finally
            {
                timer.Stop();
                scroll.PreviewDragEnter -= over;
                scroll.PreviewDragOver -= over;
                scroll.PreviewDragLeave -= leave;
                scroll.PreviewDrop -= drop;
                scroll.ClearValue(AllowDropProperty);
                overlay.Children.Remove(mark);
            }
            if (dropped != null && TaskHierarchy.Reorder(store, source.Task, source.Path, source.Day,
                dropped.Row.Task, dropped.Row.Path, dropped.Row.Day, dropAfter, undo => Persist(this, undo), weekly))
                Render(false);
        }
    }
}
