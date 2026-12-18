using System.Globalization;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;
using SimpleSharp.TestEngine;

namespace Ate.Views;

internal static class TestPlanPreview
{
    internal static Control Create(TestPlanDefinition plan, Theme theme, Control? commands = null, MusicGuiDemo? editor = null)
    {
        var content = new Panel { Margin = new Thickness(32, 22), Spacing = 7 };
        var muted = theme.Get(Theme.Keys.MutedForeground);
        var accent = theme.Get(Theme.Keys.Accent);
        content.Add(new TextBlock { Text = plan.Title ?? plan.Id, FontSize = 26, Wrap = true });
        content.Add(new TextBlock { Text = $"{plan.Id}  ·  v{plan.Version}  ·  " + (editor == null ? "只读" : "可编辑目标控件"), Foreground = muted });
        if (commands != null) content.Add(commands);
        if (plan.Configuration.Count > 0)
        {
            var sensitive = plan.Inputs.Where(input => input.Sensitive).Select(input => input.Name).ToHashSet(StringComparer.Ordinal);
            AddSection("用例参数");
            foreach (var (name, value) in plan.Configuration)
                content.Add(new TextBlock { Text = $"{name}  ·  {(sensitive.Contains(name) ? "••••" : FormatValue(value))}", Wrap = true });
        }
        AddPhase("准备", plan.Setup);
        AddPhase("测试步骤", plan.Main);
        AddPhase("清理", plan.Cleanup);
        return new ScrollViewer { Content = content };

        void AddSection(string text) => content.Add(new TextBlock
        {
            Text = text, FontSize = 17, Foreground = accent, Margin = new Thickness(0, 9, 0, 0)
        });

        void AddPhase(string label, TestStepDefinition root)
        {
            AddSection(label);
            if (root.Kind == TestNodeKind.Sequence)
                foreach (var child in root.Children) AddStep(child, 0);
            else AddStep(root, 0);
        }

        void AddStep(TestStepDefinition step, int depth)
        {
            var row = new Grid { ColumnSpec = "200,*,auto", Margin = new Thickness(22 * depth, 0, 0, 0) };
            row.Add(new TextBlock { Text = step.Title ?? step.Id, Wrap = true });
            var detail = new TextBlock { Text = DescribeStep(step), Foreground = muted, Wrap = true };
            Grid.SetColumn(detail, 1);
            row.Add(detail);
            if (editor?.StepControls(step, updated => detail.Text = DescribeStep(updated)) is { } actions)
            {
                Grid.SetColumn(actions, 2);
                row.Add(actions);
            }
            content.Add(row);
            foreach (var child in step.Children) AddStep(child, depth + 1);
        }
    }

    private static string DescribeStep(TestStepDefinition step)
    {
        var arguments = step.Arguments.Select(pair => $"{pair.Key} = " + (pair.Value.Source switch
        {
            TestBindingSource.Literal when step.TypeId == "gui.text.secret" && pair.Key == "text" => "••••",
            TestBindingSource.Literal when pair.Value.Value is { } value => FormatValue(value),
            _ => $"{pair.Value.Source}.{pair.Value.Name}"
        }));
        return string.Join("  ·  ", arguments.Prepend(step.TypeId ?? step.Kind.ToString()));
    }

    private static string FormatValue(TestValue value) => value.Kind switch
    {
        TestValueKind.Text => value.Text ?? "",
        TestValueKind.Number => value.Number.ToString(CultureInfo.InvariantCulture),
        TestValueKind.Boolean => value.Boolean ? "true" : "false",
        TestValueKind.Array when value.Items.All(item => item.Fields.ContainsKey("selector")) =>
            string.Join(" / ", value.Items.Select(item => item.Fields["selector"].Text)),
        _ => value.Kind.ToString()
    };
}
