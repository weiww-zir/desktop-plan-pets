using System;
using System.IO;
using System.Linq;

namespace Xiaohei
{
    internal static class TaskHierarchyCheck
    {
        private static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }

        private static void Main()
        {
            var now = new DateTime(2026, 12, 3, 10, 0, 0);
            var dir = Path.Combine("work", "task-hierarchy-" + Guid.NewGuid().ToString("N"));
            var store = new Store(dir, () => now);
            var daily = new TaskItem { Id = "daily", Day = "2026-12-03", Title = "每日", Notes = "开发\n复核" };
            var project = new TaskItem { Id = "project", IsLongTerm = true, Title = "项目", Notes = "整理\n整理", Done = true };
            var future = new TaskItem { Id = "future", Day = "2026-12-04", Title = "下次\r\n复核\r完成\n结果", Notes = "确认" };
            store.Tasks.AddRange(new[] { daily, project, future });
            var branch = daily.Steps[0];
            var child = new PlanStep { Title = "接口" };
            branch.Children.Add(child);
            daily.Steps[1].Done = true;
            foreach (var s in project.Steps) s.Done = true;
            store.Save();
            Func<Action, bool> save = rollback => { store.Save(); return true; };
            Func<Action, bool> fail = rollback => { rollback(); return false; };
            var root = new PlanStep[0];
            var source = new[] { branch };
            var choices = TaskHierarchy.Parents(store, daily, source).ToList();
            Check(choices.All(t => t.Task != daily || t.Path.SequenceEqual(new[] { daily.Steps[1] })),
                "Targets include the current parent or the moving branch");
            Check(choices.Any(t => t.Task == future && t.Label.Contains(future.Day)), "Missing another date");
            var duplicates = choices.Where(t => t.Task == project && t.Path.Length == 1).ToList();
            Check(duplicates.Count == 2 && duplicates[0].Label != duplicates[1].Label &&
                duplicates[1].Label.Contains("长期任务"), "Duplicate parents are ambiguous");
            var illegal = new TaskParentChoice(daily, new[] { branch, child }, child.Title);
            Check(!TaskHierarchy.Move(store, daily, source, illegal, a => { throw new Exception("Cycle"); }),
                "Illegal move into descendant");

            var target = duplicates[1];
            Check(!TaskHierarchy.Move(store, daily, source, target, fail) && daily.Steps[0] == branch &&
                !daily.Done && project.Done && project.Steps[1].Done && project.Steps[1].Children.Count == 0,
                "A failed move changed sibling order or completion flags");
            Check(TaskHierarchy.Move(store, daily, source, target, save) && daily.Done && !project.Done &&
                project.Steps[0].Done && !project.Steps[1].Done && project.Steps[1].Children.Single() == branch &&
                branch.Children.Single() == child, "Cross-task move lost a child or changed the wrong parent");
            Check(!TaskHierarchy.Move(store, daily, source, target, save), "Stale path moved a second time");

            var projectRoot = TaskHierarchy.Parents(store, project, new[] { project.Steps[1], branch })
                .Single(t => t.Task == project && t.Path.Length == 0);
            Check(TaskHierarchy.Move(store, project, new[] { project.Steps[1], branch }, projectRoot, save) &&
                project.Steps.Last() == branch && project.Steps[1].Children.Count == 0 && !project.Steps[1].Done,
                "Promotion within a tree changed the last child's former parent flag");

            var rootChoices = TaskHierarchy.Parents(store, future, root).ToList();
            Check(rootChoices.All(c => c.Task != future), "Top-level task could choose its own descendant");
            target = rootChoices.Single(c => c.Task == daily && c.Path.Length == 0);
            Check(!TaskHierarchy.Move(store, future, root, target, fail) && store.Tasks[2] == future &&
                daily.Done && daily.Steps.Count == 1, "Root conversion rollback lost the source or touched the destination");
            Check(TaskHierarchy.Move(store, future, root, target, save) && !store.Tasks.Contains(future) &&
                !daily.Done && daily.Steps.Last().Title == "下次 复核 完成 结果" && daily.Steps.Last().Children.Single() == future.Steps[0],
                "Conversion failed to carry all children");
            var reloaded = new Store(dir, () => now);
            var saved = reloaded.Tasks.Single(t => t.Id == daily.Id).Steps.Last();
            Check(!reloaded.RecoveredFromBackup && reloaded.Tasks.Count == 2 && saved.Title == "下次 复核 完成 结果" &&
                saved.Children.Single().Title == "确认" &&
                reloaded.Tasks.Single(t => t.IsLongTerm).Steps.Last().Children.Single().Title == "接口",
                "Reload lost the moved branches");
            CheckReordering();
            Console.WriteLine("Passed hierarchy filtering, subtree moves, sibling reordering, parent progress, rollback and reload.");
        }

        private static void CheckReordering()
        {
            var now = new DateTime(2026, 12, 8, 10, 0, 0);
            var dir = Path.Combine("work", "task-order-" + Guid.NewGuid().ToString("N"));
            var store = new Store(dir, () => now);
            var first = new TaskItem { Id = "first", Day = "2026-12-08", Title = "同名" };
            var next = new TaskItem { Id = "next", Day = "2026-12-09", Title = "明天" };
            var project = new TaskItem { Id = "project", IsLongTerm = true, Title = "长期" };
            var pinned = new TaskItem { Id = "red", Day = first.Day, Title = "提醒" };
            pinned.Schedule.Alert = true;
            var last = new TaskItem { Id = "last", Day = first.Day, Title = first.Title, Notes = "子项\n子项" };
            var branch = last.Steps[1];
            branch.Done = true;
            branch.Children.Add(new PlanStep { Title = "详情", Done = true });
            var original = new[] { first, next, project, pinned, last };
            store.Tasks.AddRange(original);
            store.Save();
            var root = new PlanStep[0];
            Func<Action, bool> noSave = rollback => { throw new InvalidOperationException("Invalid drop attempted to save"); };
            Func<Action, bool> save = rollback => { store.Save(); return true; };
            foreach (var target in new[] { first, next, project })
                Check(!TaskHierarchy.Reorder(store, first, root, now, target, root, now, false, noSave),
                    "Accepted itself, another date or list");
            Check(!TaskHierarchy.Reorder(store, first, root, now, last, root, now, false, noSave),
                "Moving before the next visible task should do nothing");
            Check(!TaskHierarchy.Reorder(store, last, root, now, first, root, now, false,
                rollback => { rollback(); return false; }) && store.Tasks.SequenceEqual(original),
                "Rollback failed to restore exact slots");
            Check(TaskHierarchy.Reorder(store, last, root, now, first, root, now, false, save, weekly: true) &&
                store.Tasks.SequenceEqual(new[] { last, next, project, pinned, first }), "Week reordering moved hidden rows");
            var sibling = last.Steps[0];
            Check(!TaskHierarchy.Reorder(store, last, new[] { branch }, now, last, new[] { branch, branch.Children[0] },
                now, true, noSave), "Dropped a branch on its descendant");
            Check(!TaskHierarchy.Reorder(store, last, new[] { sibling }, now, last, new[] { branch }, now, true, noSave),
                "Dropped an unfinished step amongst completed steps");
            sibling.Done = true;
            sibling.Children.Add(new PlanStep { Title = "详情" });
            Check(!TaskHierarchy.Reorder(store, last, new[] { sibling }, now, last, new[] { branch }, now, true, noSave),
                "A checked parent with an unchecked child entered the fully checked group");
            sibling.Children[0].Done = true;
            Check(!TaskHierarchy.Reorder(store, last, new[] { sibling, sibling.Children[0] }, now,
                last, new[] { branch, branch.Children[0] }, now, true, noSave), "Dropped between different parents");
            Check(TaskHierarchy.Reorder(store, last, new[] { sibling }, now, last, new[] { branch }, now, true, save) &&
                last.Steps[0] == branch && branch.Done && branch.Children.Single().Done, "Lost same-name branch or progress");
            var reloaded = new Store(dir, () => now);
            Check(reloaded.Tasks.Select(t => t.Id).SequenceEqual(new[] { "last", "next", "project", "red", "first" }) &&
                reloaded.Tasks[0].Steps[0].Children.Single().Done, "Reload changed task or subtask order");
            Check(store.OrderWithAlerts(pinned) && !store.OrderWithAlerts(last), "Default reminders were not sorted first");
            Check(!TaskHierarchy.Reorder(store, last, root, now, pinned, root, now, false, rollback => { rollback(); return false; }) &&
                !last.ManualAlertOrder.HasValue && !store.OrderWithAlerts(last), "Failed cross-reminder drop left a manual rank");
            Check(TaskHierarchy.Reorder(store, last, root, now, pinned, root, now, false, save) &&
                store.Tasks.IndexOf(last) < store.Tasks.IndexOf(pinned) && store.OrderWithAlerts(last) && !store.IsAlert(last) &&
                store.IsAlert(pinned), "Moving a normal task before a reminder altered reminder state or failed to save");
            reloaded = new Store(dir, () => now);
            var loadedFirst = reloaded.Tasks.OrderBy(t => t.Done).ThenByDescending(reloaded.OrderWithAlerts).First();
            Check(loadedFirst.Id == last.Id && !reloaded.IsAlert(loadedFirst), "Manual priority did not survive reload");
            first.Done = true;
            Check(!TaskHierarchy.Reorder(store, last, root, now, first, root, now, false, noSave), "Crossed completion groups");
            first.Done = false;
            Check(TaskHierarchy.Reorder(store, pinned, root, now, first, root, now, true, save) && store.IsAlert(pinned) &&
                !store.OrderWithAlerts(pinned) && store.Tasks.IndexOf(first) < store.Tasks.IndexOf(pinned),
                "Moving a red reminder down changed its color or failed to change its order");
            var otherProject = new TaskItem { Id = "other-project", Title = "长期计划", IsLongTerm = true };
            store.Tasks.Add(otherProject);
            Check(TaskHierarchy.Reorder(store, otherProject, root, now, project, root, now, false, save) &&
                store.Tasks[2] == otherProject && store.Tasks.Last() == project, "Long-term order was not saved");
            now = now.Date.AddHours(19);
            store.ApplySchedule(now);
            Check(TaskHierarchy.CanReorder(store, first, root, now, last, root, now) &&
                !TaskHierarchy.CanReorder(store, first, root, now, last, root, now, weekly: true) &&
                TaskHierarchy.CanReorder(store, first, root, now.AddDays(1), last, root, now.AddDays(1), weekly: true),
                "Carried tasks used the wrong displayed day");
        }
    }
}
