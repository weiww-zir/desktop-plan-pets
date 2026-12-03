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
            Console.WriteLine("Passed hierarchy filtering, subtree moves, parent progress, duplicate names, rollback and reload.");
        }
    }
}
