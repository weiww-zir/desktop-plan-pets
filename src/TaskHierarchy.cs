using System;
using System.Collections.Generic;
using System.Linq;

namespace Xiaohei
{
    internal sealed class TaskParentChoice
    {
        internal TaskItem Task { get; private set; }
        internal PlanStep[] Path { get; private set; }
        public string Label { get; private set; }

        internal TaskParentChoice(TaskItem task, PlanStep[] path, string label)
        {
            Task = task;
            Path = path;
            Label = label;
        }
    }

    internal static class TaskHierarchy
    {
        internal static IEnumerable<TaskParentChoice> Parents(Store store, TaskItem source, PlanStep[] path)
        {
            if (!IsCurrentPath(store, source, path)) yield break;
            foreach (var entry in NamedSiblings(store.Tasks,
                t => (t.IsLongTerm ? "长期任务" : t.Day) + " · " + t.Title))
            {
                if (entry.Key == source && path.Length == 0) continue;
                var root = new TaskParentChoice(entry.Key, new PlanStep[0], entry.Value);
                var skip = entry.Key == source ? path.LastOrDefault() : null;
                foreach (var candidate in Branch(root, skip))
                    if (CanMoveTo(source, path, candidate)) yield return candidate;
            }
        }

        private static IEnumerable<TaskParentChoice> Branch(TaskParentChoice parent, PlanStep skip)
        {
            yield return parent;
            var children = Children(parent.Task, parent.Path.LastOrDefault());
            foreach (var entry in NamedSiblings(children, s => s.Title))
            {
                if (entry.Key == skip) continue;
                var child = new TaskParentChoice(parent.Task, parent.Path.Concat(new[] { entry.Key }).ToArray(),
                    parent.Label + " › " + entry.Value);
                foreach (var candidate in Branch(child, skip)) yield return candidate;
            }
        }

        // Keep the list in task order, including when two siblings have the same name.
        private static IEnumerable<KeyValuePair<T, string>> NamedSiblings<T>(IList<T> items, Func<T, string> name)
        {
            var totals = items.ToLookup(name);
            var seen = new Dictionary<string, int>();
            foreach (var item in items)
            {
                string label = name(item);
                if (totals[label].Skip(1).Any())
                {
                    int index;
                    seen.TryGetValue(label, out index);
                    seen[label] = index + 1;
                    label += "（" + (index + 1) + "）";
                }
                yield return new KeyValuePair<T, string>(item, label);
            }
        }

        private static List<PlanStep> Children(TaskItem task, PlanStep step)
        {
            return step == null ? task.Steps : step.Children;
        }

        private static bool IsCurrentPath(Store store, TaskItem task, PlanStep[] path)
        {
            if (!store.Tasks.Contains(task)) return false;
            var children = task.Steps;
            foreach (var step in path)
            {
                if (!children.Contains(step)) return false;
                children = step.Children;
            }
            return true;
        }

        private static bool CanMoveTo(TaskItem source, PlanStep[] path, TaskParentChoice target)
        {
            if (source != target.Task) return true;
            if (path.Length == 0 || target.Path.Contains(path.Last())) return false;
            var oldParent = path.Length == 1 ? null : path[path.Length - 2];
            return target.Path.LastOrDefault() != oldParent;
        }

        internal static bool Move(Store store, TaskItem source, PlanStep[] path, TaskParentChoice target,
            Func<Action, bool> persist)
        {
            if (target == null || !IsCurrentPath(store, source, path) ||
                !IsCurrentPath(store, target.Task, target.Path) || !CanMoveTo(source, path, target)) return false;

            var oldParents = path.Take(Math.Max(0, path.Length - 1)).ToArray();
            var original = Children(source, oldParents.LastOrDefault());
            var destination = Children(target.Task, target.Path.LastOrDefault());
            var oldFlags = oldParents.Concat(target.Path).Distinct().ToDictionary(s => s, s => s.Done);
            bool sourceDone = source.Done, targetDone = target.Task.Done;
            var moved = path.LastOrDefault();
            int index;
            if (moved == null)
            {
                index = store.Tasks.IndexOf(source);
                // Legacy top-level titles may span lines; stored step titles are single-line.
                string title = source.Title.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
                moved = new PlanStep { Title = title, Done = source.Done };
                moved.Children.AddRange(source.Steps);
                store.Tasks.RemoveAt(index);
            }
            else
            {
                index = original.IndexOf(moved);
                original.RemoveAt(index);
                UpdateProgress(source, oldParents);
            }
            destination.Add(moved);
            UpdateProgress(target.Task, target.Path);
            return persist(delegate
            {
                destination.Remove(moved);
                if (path.Length == 0) store.Tasks.Insert(index, source);
                else original.Insert(index, moved);
                foreach (var entry in oldFlags) entry.Key.Done = entry.Value;
                source.Done = sourceDone;
                target.Task.Done = targetDone;
            });
        }

        private static void UpdateProgress(TaskItem task, PlanStep[] parents)
        {
            for (int i = parents.Length - 1; i >= 0; i--)
            {
                var parent = parents[i];
                if (parent.Children.Count > 0) parent.Done = parent.Children.All(s => s.Done);
            }
            if (task.Steps.Count > 0) task.Done = task.Steps.All(s => s.Done);
        }
    }
}
