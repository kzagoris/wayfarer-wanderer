namespace WayfarerWanderer.Jvm.Coverage;

/// <summary>How much of one thing (lines, branches, methods, classes) ran.</summary>
public readonly record struct CoverageCount(int Covered, int Missed)
{
    public int Total => Covered + Missed;

    /// <summary>The share that ran, from 0 to 100; null of nothing, which is neither covered nor missed.</summary>
    public double? Percent => Total == 0 ? null : 100.0 * Covered / Total;

    public static CoverageCount operator +(CoverageCount a, CoverageCount b) => new(a.Covered + b.Covered, a.Missed + b.Missed);
}

/// <summary>What came of a line: it did not run, some of it or of its branches did, or all did.</summary>
public enum LineCoverage
{
    Missed,
    Partial,
    Covered,
}

/// <summary>A line of code (from one, as its file has it) by the instructions and the branches that ran.</summary>
public readonly record struct CoverageLine(int Line, CoverageCount Instructions, CoverageCount Branches)
{
    public LineCoverage State => Instructions.Covered == 0 && Branches.Covered == 0 ? LineCoverage.Missed
        : Instructions.Missed > 0 || Branches.Missed > 0 ? LineCoverage.Partial : LineCoverage.Covered;
}

/// <summary>A method of a class, or a function of a Kotlin file.</summary>
/// <param name="Line">Its first line with code, from one; zero where the class file says none.</param>
public sealed record CoverageMethod(string Name, string Descriptor, int Line, CoverageCount Lines, CoverageCount Branches)
{
    public bool Ran => Lines.Covered > 0;
}

/// <summary>A class with those nested in it.</summary>
/// <param name="Name">Its name after the package.</param>
/// <param name="Path">Its source in the project; null where none was found.</param>
/// <param name="Classes">How many of it and its nested classes ran.</param>
public sealed record CoverageClass(string Name, string? Path, CoverageCount Classes, CoverageCount Methods, CoverageCount Lines, CoverageCount Branches,
    IReadOnlyList<CoverageMethod> Members);

public sealed record CoveragePackage(string Name, IReadOnlyList<CoverageClass> Classes);

public sealed record CoverageModule(string Name, IReadOnlyList<CoveragePackage> Packages);

/// <summary>What a run of tests with coverage ran of the project's own code, its tests aside.</summary>
/// <param name="Title">The tests that ran, as they are told of.</param>
/// <param name="Started">When the run began, in UTC: a source written since is not the one that was measured.</param>
/// <param name="Files">Each source's lines with code by its path, in their order.</param>
public sealed record CoverageReport(string Title, DateTime Started, IReadOnlyList<CoverageModule> Modules,
    IReadOnlyDictionary<string, IReadOnlyList<CoverageLine>> Files)
{
    public CoverageCount Lines => Sum(one => one.Lines);

    public CoverageCount Branches => Sum(one => one.Branches);

    private CoverageCount Sum(Func<CoverageClass, CoverageCount> of) =>
        Modules.SelectMany(module => module.Packages).SelectMany(package => package.Classes).Aggregate(default(CoverageCount), (sum, one) => sum + of(one));
}
