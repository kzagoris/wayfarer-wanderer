using WayfarerWanderer.Jvm;
using Xunit;

namespace WayfarerWanderer.Tests;

public sealed class GradleTaskConfigurationTests
{
    [Fact]
    public void DiscoveryIncludesUngroupedRootAndQualifiedSubprojectTasks()
    {
        string[] report = [
            "------------------------------------------------------------",
            "Tasks runnable from root project 'proxenos'",
            "------------------------------------------------------------",
            "",
            "Application tasks",
            "-----------------",
            "gui:run - Runs this project.",
            "",
            "Other tasks",
            "-----------",
            "runGui",
            "tools:gui:runGui",
            "",
            "Rules",
            "-----",
            "Pattern: clean<TaskName>: Cleans a task.",
        ];

        Assert.Equal([":gui:run", ":runGui", ":tools:gui:runGui"], GradleTaskDiscovery.Parse(report));
    }
}
