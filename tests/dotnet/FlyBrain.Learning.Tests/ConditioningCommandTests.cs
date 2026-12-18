using FlyBrain.Learning.Conditioning;
using Learning.Experiments;
using Xunit;

namespace FlyBrain.Learning.Tests;

/// <summary>Task 0011 L5: the experiment runner's command line.</summary>
public sealed class ConditioningCommandTests
{
    [Fact]
    public void Parse_ReadsTheProtocolSeedsConditionsAndFlags()
    {
        var command = ConditioningCommand.Parse(["conditioning", "--protocol", "p.json", "--runs", "out", "--seeds", "1,3", "--conditions", "learning,zero_reward", "--smoke"]);
        Assert.Equal(("p.json", "out", true, false), (command.ProtocolPath, command.RunsRoot, command.Smoke, command.Verbose));
        Assert.Equal([1L, 3L], command.Seeds!.Order());
        Assert.Equal([ConditioningCondition.Learning, ConditioningCondition.ZeroReward], command.Conditions);

        var defaults = ConditioningCommand.Parse(["conditioning", "--protocol", "p.json"]);
        Assert.Equal((null, null, null, false), (defaults.RunsRoot, defaults.Seeds, defaults.Conditions, defaults.Smoke));
    }

    [Theory]
    [InlineData("train", "--protocol", "p")]
    [InlineData("conditioning")]
    [InlineData("conditioning", "--protocol")]
    [InlineData("conditioning", "--protocol", "p", "--conditions", "magic")]
    [InlineData("conditioning", "--protocol", "p", "--fast")]
    public void Parse_RefusesBadCommandLines(params string[] args) =>
        Assert.Throws<ArgumentException>(() => ConditioningCommand.Parse(args));
}
