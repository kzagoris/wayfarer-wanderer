namespace WayfarerWanderer.Tests;

/// <summary>Says that a window test makes the IDE catch an error on purpose, by words of its message: any other error the IDE
/// catches while a window test runs fails it (<see cref="TestsLeaveNothingBehindAttribute"/>).</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
internal sealed class ExpectsIdeErrorAttribute(string words) : Attribute
{
    public string Words => words;
}
