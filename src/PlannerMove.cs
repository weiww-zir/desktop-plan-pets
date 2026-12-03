using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace Xiaohei
{
    internal sealed partial class Planner
    {
        private static readonly Style ParentRowStyle = (Style)XamlReader.Parse(@"
            <Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                   xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ListBoxItem'>
                <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
                <Setter Property='AutomationProperties.Name' Value='{Binding Label}'/>
                <Setter Property='Template'>
                    <Setter.Value>
                        <ControlTemplate TargetType='ListBoxItem'>
                            <Border x:Name='row' Padding='8,5' CornerRadius='7' Background='Transparent'>
                                <TextBlock Text='{Binding Label}' TextWrapping='Wrap'/>
                            </Border>
                            <ControlTemplate.Triggers>
                                <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='row' Property='Background' Value='#E1E9DE'/></Trigger>
                                <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='row' Property='Background' Value='#CBD9C8'/></Trigger>
                                <Trigger Property='IsSelected' Value='True'><Setter TargetName='row' Property='Background' Value='#BACDBB'/></Trigger>
                            </ControlTemplate.Triggers>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
            </Style>");

        private void ChooseTaskParent(TaskItem task, PlanStep[] path)
        {
            if (draftRow != null || stepRow != null)
            {
                if (!FinishOpenEditors()) return;
                Render(false);
            }
            var choices = TaskHierarchy.Parents(store, task, path).ToList();
            var dialog = new Window { Title = "转为子任务", Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = Math.Min(348, ActualWidth), Height = Math.Min(360, ActualHeight),
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, FontFamily = FontFamily };
            var body = new DockPanel { Margin = new Thickness(12, 6, 12, 10) };
            DialogPanel(dialog, "关闭父任务选择").Children.Add(body);

            var filterRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var filter = new TextBox { Template = InputSkin, Padding = new Thickness(7, 4, 7, 4),
                Background = Paper, BorderThickness = new Thickness(0), FontSize = BodySize };
            AutomationProperties.SetName(filter, "搜索父任务");
            var filterLabel = Label("搜索父任务", ControlSize, Ink);
            filterLabel.Margin = new Thickness(0, 0, 8, 0);
            filterRow.Children.Add(filterLabel);
            filterRow.Children.Add(filter);
            DockPanel.SetDock(filterRow, Dock.Top);
            body.Children.Add(filterRow);

            var list = new ListBox { ItemsSource = choices, Background = Paper, Foreground = Ink,
                BorderThickness = new Thickness(0), FontSize = BodySize, ItemContainerStyle = ParentRowStyle };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Hidden);
            AutomationProperties.SetName(list, "选择父任务");
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 8, 0, 0) };
            var cancel = Button("取消", delegate { dialog.DialogResult = false; }, Sage, Ink);
            cancel.IsCancel = true;
            var move = Button("移动", delegate
            {
                var parent = list.SelectedItem as TaskParentChoice;
                if (parent != null && TaskHierarchy.Move(store, task, path, parent, rollback => Persist(dialog, rollback)))
                    dialog.DialogResult = true;
            }, Leaf, Brushes.White);
            move.IsDefault = true;
            move.IsEnabled = false;
            move.Opacity = 0.55;
            move.Margin = new Thickness(6, 0, 0, 0);
            actions.Children.Add(cancel);
            actions.Children.Add(move);
            DockPanel.SetDock(actions, Dock.Bottom);
            body.Children.Add(actions);
            var hint = Label("移动后，日期和清单随父任务。", MetaSize, Muted);
            hint.Margin = new Thickness(0, 5, 0, 0);
            DockPanel.SetDock(hint, Dock.Bottom);
            body.Children.Add(hint);
            var listArea = new Grid();
            listArea.Children.Add(list);
            var empty = Label(choices.Count == 0 ? "没有可选的父任务" : "没有匹配的父任务", ControlSize, Muted);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.Visibility = choices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            listArea.Children.Add(empty);
            body.Children.Add(listArea);
            filter.TextChanged += delegate
            {
                string query = filter.Text.Trim();
                list.Items.Filter = item => ((TaskParentChoice)item).Label.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
                empty.Visibility = list.Items.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
            };
            list.SelectionChanged += delegate
            {
                move.IsEnabled = list.SelectedItem != null;
                move.Opacity = move.IsEnabled ? 1 : 0.55;
            };
            dialog.ContentRendered += delegate { filter.Focus(); };
            var pet = Owner as DesktopPet;
            if (pet != null) pet.WatchPlannerWindow(dialog);
            if (dialog.ShowDialog() == true) Render(false);
        }
    }
}
