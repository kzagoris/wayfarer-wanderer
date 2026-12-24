using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;

namespace WayfarerWanderer.Tests;

/// <summary>Which methods of the product start a program, read from what they are compiled to: whatever they take or answer, and whether or not they wait.</summary>
internal static partial class ProgramStarts
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Static | BindingFlags.Public).Select(field => (OpCode)field.GetValue(null)!).ToDictionary(code => code.Value);

    /// <summary>The methods of <paramref name="products"/> that call what starts a program: the system's, or a method of <paramref name="libraries"/> that comes to that.</summary>
    /// <param name="starters">What starts one in a way of its own, as <c>Type.Method</c>.</param>
    public static string[] In(IReadOnlyList<Assembly> products, IReadOnlyList<Assembly> libraries, params string[] starters)
    {
        (string Caller, string[] Calls)[] below = [.. libraries.SelectMany(Calls)];
        HashSet<string> starting = ["System.Diagnostics.Process.Start", .. starters];
        while (below.Where(method => !starting.Contains(method.Caller) && method.Calls.Any(starting.Contains)).Select(method => method.Caller).ToArray() is { Length: > 0 } more) starting.UnionWith(more);
        return [.. products.SelectMany(Calls).Where(method => method.Calls.Any(starting.Contains)).Select(method => Short().Replace(method.Caller, "")).Distinct().Order(StringComparer.Ordinal)];
    }

    /// <summary>Each method with what it calls. What a method is made into (its closures, its states) is that method's own.</summary>
    private static IEnumerable<(string Caller, string[] Calls)> Calls(Assembly assembly)
    {
        foreach (Type type in assembly.GetTypes())
        {
            foreach (MethodBase method in type.GetMethods(All).Concat<MethodBase>(type.GetConstructors(All)))
            {
                if (method.GetMethodBody()?.GetILAsByteArray() is not { } body) continue;
                Type[]? ofType = type.IsGenericType ? type.GetGenericArguments() : null, ofMethod = method.IsGenericMethod ? method.GetGenericArguments() : null;
                List<string> called = [];
                for (int at = 0; at < body.Length;)
                {
                    short value = body[at++];
                    if (value == 0xFE) value = unchecked((short)(0xFE00 | body[at++]));
                    OpCode code = Codes[value];
                    if (code.OperandType is OperandType.InlineMethod or OperandType.InlineTok)
                    {
                        if (method.Module.ResolveMember(BitConverter.ToInt32(body, at), ofType, ofMethod) is MethodBase target) called.Add(Name(target));
                    }
                    at += code.OperandType switch
                    {
                        OperandType.InlineNone => 0,
                        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                        OperandType.InlineVar => 2,
                        OperandType.InlineI8 or OperandType.InlineR => 8,
                        OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(body, at),
                        _ => 4,
                    };
                }
                yield return (Name(method), [.. called]);
            }
        }
    }

    /// <summary>A method by the names a person wrote: a closure's or a state machine's have in them whose it is.</summary>
    private static string Name(MethodBase method)
    {
        Type type = method.DeclaringType!;
        string? name = IsMade(type.Name) && !IsMade(method.Name) ? null : Written(method.Name);
        for (; IsMade(type.Name) && type.DeclaringType is { } outer; type = outer) name ??= Written(type.Name);
        return $"{type.FullName?.Replace('+', '.') ?? $"{type.Namespace}.{type.Name}"}.{name ?? method.Name}";
    }

    private static bool IsMade(string name) => name.StartsWith('<');

    private static string? Written(string name) => !IsMade(name) ? name : Of().Match(name) is { Success: true } of ? of.Groups[1].Value : null;

    [GeneratedRegex("<([^<>]+)>")]
    private static partial Regex Of();

    [GeneratedRegex(@"^WayfarerWanderer\.")]
    private static partial Regex Short();
}
