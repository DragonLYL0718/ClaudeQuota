using QuotaRings.Core;

namespace QuotaRings.Tests;

public class LayoutTests
{
    private static readonly string[] Ids = ["claude", "gpt", "gemini"];

    private static WidgetConfig W(params string[] accounts) => new() { Accounts = accounts };

    [Fact]
    public void EachAccountShowsInOneWidgetOnly()
    {
        // An "all accounts" widget and a single-AI one: the single keeps its AI, "all" takes the rest.
        var (widgets, hidden) = WidgetLayout.Normalize([W(), W("gpt")], Ids, []);
        Assert.Equal(["claude", "gemini"], widgets[0].Accounts);
        Assert.Equal(["gpt"], widgets[1].Accounts);
        Assert.Empty(hidden);
    }

    [Fact]
    public void DuplicatesGoToTheFirstWidgetAndEmptyWidgetsAreDropped()
    {
        var (widgets, _) = WidgetLayout.Normalize([W("gpt", "claude"), W("gpt"), W("gemini")], Ids, []);
        Assert.Equal(2, widgets.Count);
        Assert.Equal(["claude", "gpt"], widgets[0].Accounts); // in the accounts' own order
        Assert.Equal(["gemini"], widgets[1].Accounts);
    }

    [Fact]
    public void NewAccountsJoinTheFirstWidgetAndHiddenOnesStayHidden()
    {
        var (widgets, hidden) = WidgetLayout.Normalize([W("gpt")], Ids, ["gemini", "removed"]);
        Assert.Equal(["claude", "gpt"], Assert.Single(widgets).Accounts);
        Assert.Equal(["gemini"], hidden);
    }

    [Fact]
    public void RemovedAccountsLeaveTheirWidgets()
    {
        var (widgets, _) = WidgetLayout.Normalize([W("claude"), W("old")], ["claude"], []);
        Assert.Equal(["claude"], Assert.Single(widgets).Accounts);
    }

    [Fact]
    public void WithNoAccountsTheWidgetsStayEmpty()
    {
        var (widgets, hidden) = WidgetLayout.Normalize([W("x"), W()], [], ["x"]);
        Assert.Equal(2, widgets.Count);
        Assert.All(widgets, w => Assert.Empty(w.Accounts));
        Assert.Empty(hidden);
    }

    [Fact]
    public void ListsEveryGroupingTogetherFirst()
    {
        Assert.Equal(2, WidgetLayout.Partitions(["a", "b"]).Count);
        var three = WidgetLayout.Partitions(Ids);
        Assert.Equal(5, three.Count); // together, three ways of two plus one, all apart
        Assert.Single(three[0]);
        Assert.Equal(3, three[^1].Count);
        Assert.Equal(15, WidgetLayout.Partitions(["a", "b", "c", "d"]).Count);
        Assert.Equal(2, WidgetLayout.Partitions(["a", "b", "c", "d", "e"]).Count);
        Assert.True(WidgetLayout.SameGrouping([["gpt"], ["claude", "gemini"]], [["gemini", "claude"], ["gpt"]]));
        Assert.False(WidgetLayout.SameGrouping([["gpt", "claude"], ["gemini"]], [["claude", "gemini"], ["gpt"]]));
    }
}
