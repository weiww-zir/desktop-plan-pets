using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Xiaohei
{
    internal static class NestedStoreCheck
    {
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void Main()
        {
            string dir = Path.Combine("work", "nested-store-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "planner.xml");
            var now = new DateTime(2026, 12, 1, 10, 0, 0);
            var store = new Store(dir, () => now);
            var task = new TaskItem { Id = "daily", Day = "2026-12-01", Title = "测试", Notes = "复核\n演示\n复核" };
            store.Tasks.Add(task);
            store.Save();
            Check((string)XDocument.Load(path).Root.Attribute("version") == "3", "Flat task changed format");

            var branch = task.Steps[2];
            branch.Done = true;
            var child = new PlanStep { Title = "  录制\t<演示> & 解释 🐈  ", Done = true };
            branch.Children.Add(child);
            child.Children.Add(new PlanStep { Title = "回放", Done = true });
            task.SetPlan("复核\n复核\n演示");
            Check(task.Steps[1] == branch && !task.Steps[0].Done && task.Steps[0].Children.Count == 0,
                "Reordering duplicate titles moved the wrong branch");
            task.SetPlan("复核\n复核结果\n演示");
            Check(task.Steps[1].Children.Single() == child && task.Steps[1].Done && branch.Title == "复核",
                "Renaming must preserve descendants and leave the rollback snapshot intact");

            var longTerm = new TaskItem { Id = "long", IsLongTerm = true, Title = "长期事项", Notes = "学习" };
            var last = longTerm.Steps.Single();
            for (int i = 1; i <= 24; i++)
            {
                var next = new PlanStep { Title = "第 " + i + " 层", Done = i % 2 == 0 };
                last.Children.Add(next);
                last = next;
            }
            store.Tasks.Add(longTerm);
            store.Save();
            Check((string)XDocument.Load(path).Root.Attribute("version") == "6" &&
                (string)XDocument.Load(path + ".bak").Root.Attribute("version") == "3",
                "Old readers must reject nested files and the flat backup must survive the upgrade");
            store = new Store(dir, () => now);
            var saved = store.Tasks.Single(t => t.Id == task.Id);
            var savedChild = saved.Steps[1].Children.Single();
            Check(saved.Notes == task.Notes && savedChild.Title == child.Title && savedChild.Done &&
                savedChild.Children.Single().Done, "Nested names, Unicode or completion state changed");
            var savedLong = store.Tasks.Single(t => t.IsLongTerm);
            Check(savedLong.Day == null && savedLong.AllSteps().Select(s => s.Title).SequenceEqual(longTerm.AllSteps().Select(s => s.Title))
                && savedLong.AllSteps().Select(s => s.Done).SequenceEqual(longTerm.AllSteps().Select(s => s.Done)),
                "Long-term task lost its descendant ordering or completion flags");
            now = now.Date.AddHours(18);
            store.ApplySchedule(now);
            Check(saved.Day == "2026-12-02" && store.PendingCount(now) == 1 && savedChild.Children.Count == 1,
                "Rolling over a parent lost or separately counted a child");

            var malformed = XDocument.Load(path);
            malformed.Descendants("Step").Last().Attribute("done").Remove();
            malformed.Save(path);
            var recovered = new Store(dir, () => now);
            Check(recovered.RecoveredFromBackup && recovered.Tasks.Single(t => t.IsLongTerm).AllSteps().Count() == 25,
                "Invalid deep child must recover the complete tree from backup");
            foreach (var item in recovered.Tasks)
                foreach (var step in item.Steps) step.Children.Clear();
            recovered.Save();
            Check((string)XDocument.Load(path).Root.Attribute("version") == "4",
                "Removed nesting left the flat long-term task file incompatible with existing readers");
            Console.WriteLine("Passed nested tree roundtrip, duplicate and renamed branches, rollover, formats and backup recovery.");
        }
    }
}
