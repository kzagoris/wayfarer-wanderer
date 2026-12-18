namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>How a JVM method is shown: descriptor types as Java source writes them, Java lambdas and Kotlin's
/// generated names cleaned to the method a person wrote, and the short class, package and signature beside that.
/// A library frame is one whose class is the JDK or the Kotlin runtime, which a flame graph collapses until asked
/// not to.</summary>
public static class JvmProfiledNames
{
    private static readonly string[] LibraryPrefixes =
    [
        "java/", "javax/", "jdk/", "sun/", "com/sun/", "kotlin/", "kotlinx/", "org/jetbrains/kotlin/",
    ];

    /// <summary>The parameters a method descriptor names, as Java source writes them.
    /// <c>(Ljava/lang/String;I)V</c> is <c>(String, int)</c>. The return type is not part of that list.</summary>
    public static string FormatDescriptor(string descriptor)
    {
        if (!TryReadDescriptor(descriptor, out string formatted, out string why))
        {
            throw new ArgumentException(why, nameof(descriptor));
        }
        return formatted;
    }

    /// <summary>The parameters a method descriptor names, or false when <paramref name="descriptor"/> is not a method
    /// descriptor. A display path uses this so a native frame's <c>()L;</c> stays a name and does not throw.</summary>
    public static bool TryFormatDescriptor(string? descriptor, out string formatted)
    {
        if (!TryReadDescriptor(descriptor, out formatted, out _))
        {
            formatted = string.Empty;
            return false;
        }
        return true;
    }

    /// <summary>One field or return descriptor as Java source writes it. <c>[I</c> is <c>int[]</c>,
    /// <c>[[Ljava/lang/Object;</c> is <c>Object[][]</c>, and <c>Z</c> <c>B</c> <c>C</c> <c>S</c> <c>I</c> <c>J</c>
    /// <c>F</c> <c>D</c> <c>V</c> are the primitive names.</summary>
    public static string FormatType(string descriptor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(descriptor);
        int index = 0;
        string type = ReadType(descriptor, ref index);
        if (index != descriptor.Length)
        {
            throw new ArgumentException("A type descriptor is exactly one type.", nameof(descriptor));
        }
        return type;
    }

    /// <summary>The class as a person reads it: the simple name, nested classes joined with '.', array types as
    /// <see cref="FormatType"/> writes them. A hidden-class address (<c>.0x</c>, <c>/0x</c>, <c>+0x</c>) is not part of
    /// the name. A binary class name is never a primitive descriptor, so <c>B</c> stays <c>B</c>. Empty for a native
    /// frame that names no class.</summary>
    public static string ShortClassName(string? binaryClassName)
    {
        if (string.IsNullOrWhiteSpace(binaryClassName))
        {
            return string.Empty;
        }
        if (binaryClassName[0] == '[')
        {
            return FormatType(binaryClassName);
        }
        return FormatClassName(binaryClassName);
    }

    /// <summary>The package, with dots. Empty for the default package, a primitive or primitive array, or a native
    /// frame that names no class. A hidden-class address is stripped before the package is split, so the address is
    /// never the package.</summary>
    public static string PackageName(string? binaryClassName)
    {
        string name = ClassBinaryName(binaryClassName);
        int slash = name.LastIndexOf('/');
        return slash < 0 ? string.Empty : name[..slash].Replace('/', '.');
    }

    /// <summary>The method as a list shows it: the short class, the name a person wrote, and the parameters.
    /// <c>compute$default</c> on <c>SampleKt</c> with <c>(I)I</c> is <c>SampleKt.compute(int)</c>. A descriptor that
    /// does not parse (<c>()L;</c> on a native frame) is left off, and an empty class is the method alone.</summary>
    public static string MethodSignature(JvmMethodId method)
    {
        if (string.IsNullOrWhiteSpace(method.MethodName))
        {
            return string.Empty;
        }
        string shown = DisplayMethodName(method.MethodName);
        bool parameters = TryFormatDescriptor(method.Descriptor, out string formatted);
        if (method.BinaryClassName.Length == 0)
        {
            return parameters ? shown + formatted : shown;
        }
        string type;
        try
        {
            type = ShortClassName(method.BinaryClassName);
        }
        catch (ArgumentException)
        {
            type = method.BinaryClassName;
        }
        return parameters ? $"{type}.{shown}{formatted}" : $"{type}.{shown}";
    }

    /// <summary>The method name with the compiler's suffix taken off: <c>lambda$total$0</c> is <c>total</c>,
    /// <c>main$lambda$0</c> is <c>main</c>, <c>compute$default</c> and <c>access$compute$default</c> are <c>compute</c>,
    /// and an inlined <c>map$inlined$forEach$1</c> is <c>map</c>. <c>lambda$new$0</c> is <c>&lt;init&gt;</c> and
    /// <c>lambda$static$0</c> is <c>&lt;clinit&gt;</c>. <c>invokeSuspend</c> is kept; it is the coroutine method.</summary>
    public static string DisplayMethodName(string methodName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(methodName);
        if (methodName is "<init>" or "<clinit>")
        {
            return methodName;
        }
        string name = StripKotlinLambdaChain(methodName);
        if (name.StartsWith("lambda$", StringComparison.Ordinal))
        {
            string rest = name["lambda$".Length..];
            int dollar = rest.LastIndexOf('$');
            if (dollar >= 0 && Digits(rest[(dollar + 1)..]))
            {
                string body = rest[..dollar];
                return body switch
                {
                    "" => "lambda",
                    "new" => "<init>",
                    "static" => "<clinit>",
                    _ => body,
                };
            }
            return Digits(rest) || rest.Length == 0 ? "lambda" : rest;
        }
        int inlined = name.IndexOf("$inlined$", StringComparison.Ordinal);
        if (inlined > 0)
        {
            return name[..inlined];
        }
        return StripAccessAndDefault(name);
    }

    /// <summary>Whether the class is a Kotlin file facade (<c>SampleKt</c>, or a class nested in one).</summary>
    public static bool IsKotlinFileFacade(string? binaryClassName)
    {
        string simple = SimpleName(ClassBinaryName(binaryClassName));
        int dollar = simple.IndexOf('$');
        if (dollar >= 0)
        {
            simple = simple[..dollar];
        }
        return simple.Length > 2 && simple.EndsWith("Kt", StringComparison.Ordinal) && char.IsLetterOrDigit(simple[^3]);
    }

    /// <summary>Whether the method is a Java lambda (<c>lambda$total$0</c>).</summary>
    public static bool IsJavaLambda(string methodName) =>
        !string.IsNullOrEmpty(methodName) && methodName.StartsWith("lambda$", StringComparison.Ordinal);

    /// <summary>Whether the method is a Kotlin 2 lambda (<c>main$lambda$0</c>, <c>compute$lambda$1$lambda$0</c>).
    /// javac's <c>lambda$…$n</c> is <see cref="IsJavaLambda"/>, not this.</summary>
    public static bool IsKotlinLambda(string? methodName) =>
        !string.IsNullOrEmpty(methodName)
        && !methodName.StartsWith("lambda$", StringComparison.Ordinal)
        && StripKotlinLambdaChain(methodName) != methodName;

    /// <summary>Whether the method is Kotlin's default-argument bridge (<c>compute$default</c>).</summary>
    public static bool IsKotlinDefault(string methodName) =>
        methodName is { Length: > 8 } && methodName.EndsWith("$default", StringComparison.Ordinal);

    /// <summary>Whether the method is a coroutine's continuation (<c>invokeSuspend</c>).</summary>
    public static bool IsKotlinCoroutine(string methodName) =>
        methodName is "invokeSuspend" || (methodName is not null && methodName.EndsWith("$invokeSuspend", StringComparison.Ordinal));

    /// <summary>Whether the frame is a Kotlin inline or SMAP frame (<c>$inlined$</c> on the method or the class).</summary>
    public static bool IsInlineOrSmapFrame(JvmMethodId method) =>
        method.MethodName.Contains("$inlined$", StringComparison.Ordinal)
        || method.BinaryClassName.Contains("$inlined$", StringComparison.Ordinal);

    /// <summary>Whether the method is a compiler accessor (<c>access$hidden</c>, <c>access$compute$default</c>).</summary>
    public static bool IsAccessor(string methodName) =>
        methodName is { Length: > 7 } && methodName.StartsWith("access$", StringComparison.Ordinal);

    /// <summary>Whether the frame is generated: a Java or Kotlin lambda, a default bridge, a coroutine, an inline frame,
    /// or an accessor. A Kotlin <c>internal</c> function (<c>compute$app_main</c>) is a method a person wrote.</summary>
    public static bool IsSyntheticFrame(JvmMethodId method) =>
        IsJavaLambda(method.MethodName)
        || IsKotlinLambda(method.MethodName)
        || IsKotlinDefault(method.MethodName)
        || IsKotlinCoroutine(method.MethodName)
        || IsInlineOrSmapFrame(method)
        || IsAccessor(method.MethodName);

    /// <summary>Whether a flame graph treats the frame as library code: the JDK (<c>java</c>, <c>javax</c>, <c>jdk</c>,
    /// <c>sun</c>, <c>com.sun</c>) or the Kotlin runtime (<c>kotlin</c>, <c>kotlinx</c>, <c>org.jetbrains.kotlin</c>).
    /// Names may use '/' or '.'. False for a native frame that names no class or an unclosed array descriptor.</summary>
    public static bool IsLibraryFrame(string? binaryClassName)
    {
        string name = ClassBinaryName(binaryClassName);
        if (name.Length == 0)
        {
            return false;
        }
        foreach (string prefix in LibraryPrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The class in internal form (<c>java/lang/String</c>). Null and whitespace are the empty name a native
    /// frame uses. A trailing hidden-class address is kept, with its separator written <c>.0x</c>, so
    /// <c>a.B$$Lambda.0x1234</c> and <c>a/B$$Lambda/0x1234</c> are one class. Dots elsewhere become '/'.</summary>
    internal static string CanonicalBinaryClassName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }
        name = name.Trim();
        int arrays = 0;
        while (arrays < name.Length && name[arrays] == '[')
        {
            arrays++;
        }
        string body = name[arrays..];
        bool objectDescriptor = body.Length >= 2 && body[0] == 'L' && body[^1] == ';';
        if (objectDescriptor)
        {
            body = body[1..^1];
        }
        body = CanonicalClassBody(body);
        if (arrays == 0)
        {
            return body;
        }
        if (objectDescriptor || body.AsSpan().Contains('/'))
        {
            return new string('[', arrays) + "L" + body + ";";
        }
        return new string('[', arrays) + body;
    }

    private static bool TryReadDescriptor(string? descriptor, out string formatted, out string why)
    {
        formatted = string.Empty;
        if (string.IsNullOrWhiteSpace(descriptor))
        {
            why = "A method descriptor is required.";
            return false;
        }
        if (descriptor[0] != '(')
        {
            why = "A method descriptor starts with '('.";
            return false;
        }
        int index = 1;
        List<string> args = [];
        while (index < descriptor.Length && descriptor[index] != ')')
        {
            if (descriptor[index] == 'V')
            {
                why = "void is not a parameter type.";
                return false;
            }
            if (!TryReadType(descriptor, ref index, out string type, out why))
            {
                return false;
            }
            args.Add(type);
        }
        if (index >= descriptor.Length || descriptor[index] != ')')
        {
            why = "A method descriptor closes its parameters with ')'.";
            return false;
        }
        index++;
        if (!TryReadType(descriptor, ref index, out _, out why))
        {
            return false;
        }
        if (index != descriptor.Length)
        {
            why = "A method descriptor has nothing after its return type.";
            return false;
        }
        formatted = "(" + string.Join(", ", args) + ")";
        why = string.Empty;
        return true;
    }

    private static string ReadType(string descriptor, ref int index)
    {
        if (!TryReadType(descriptor, ref index, out string type, out string why))
        {
            throw new ArgumentException(why, nameof(descriptor));
        }
        return type;
    }

    private static bool TryReadType(string descriptor, ref int index, out string type, out string why)
    {
        type = string.Empty;
        if ((uint)index >= (uint)descriptor.Length)
        {
            why = "A descriptor ended before its type did.";
            return false;
        }
        int arrays = 0;
        while (index < descriptor.Length && descriptor[index] == '[')
        {
            arrays++;
            index++;
        }
        if (index >= descriptor.Length)
        {
            why = "An array descriptor has no element type.";
            return false;
        }
        char kind = descriptor[index++];
        string name;
        switch (kind)
        {
            case 'Z':
                name = "boolean";
                break;
            case 'B':
                name = "byte";
                break;
            case 'C':
                name = "char";
                break;
            case 'S':
                name = "short";
                break;
            case 'I':
                name = "int";
                break;
            case 'J':
                name = "long";
                break;
            case 'F':
                name = "float";
                break;
            case 'D':
                name = "double";
                break;
            case 'V':
                if (arrays != 0)
                {
                    why = "void is not an array element.";
                    return false;
                }
                name = "void";
                break;
            case 'L':
                if (!TryReadClass(descriptor, ref index, out name, out why))
                {
                    return false;
                }
                break;
            default:
                why = $"'{kind}' is not a type in a descriptor.";
                return false;
        }
        if (arrays > 255)
        {
            why = "A type has at most 255 array dimensions.";
            return false;
        }
        type = arrays == 0 ? name : name + ArraySuffix(arrays);
        why = string.Empty;
        return true;
    }

    private static string ArraySuffix(int arrays)
    {
        Span<char> suffix = stackalloc char[arrays * 2];
        for (int i = 0; i < arrays; i++)
        {
            suffix[i * 2] = '[';
            suffix[(i * 2) + 1] = ']';
        }
        return new string(suffix);
    }

    private static bool TryReadClass(string descriptor, ref int index, out string name, out string why)
    {
        int start = index;
        int end = descriptor.IndexOf(';', index);
        if (end < 0)
        {
            name = string.Empty;
            why = "An object type is not closed with ';'.";
            return false;
        }
        if (end == start)
        {
            name = string.Empty;
            why = "An object type has an empty name.";
            return false;
        }
        index = end + 1;
        name = FormatClassName(descriptor[start..end]);
        why = string.Empty;
        return true;
    }

    /// <summary>The simple class a person reads. No primitive-descriptor detection: <c>B</c> is a class named B.</summary>
    private static string FormatClassName(string binaryClassName)
    {
        string name = WithoutHiddenSuffix(binaryClassName).Replace('.', '/');
        int slash = name.LastIndexOf('/');
        string simple = slash < 0 ? name : name[(slash + 1)..];
        return Nested(simple);
    }

    /// <summary>Nested classes joined with one '.'. A run of '$' is one separator, and a leading '$' (<c>$Proxy1</c>)
    /// is not a dot.</summary>
    private static string Nested(string simple)
    {
        if (simple.IndexOf('$') < 0)
        {
            return simple;
        }
        string[] parts = simple.Split('$', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? simple : string.Join('.', parts);
    }

    private static string ClassBinaryName(string? binaryClassName)
    {
        if (string.IsNullOrWhiteSpace(binaryClassName))
        {
            return string.Empty;
        }
        if (binaryClassName[0] != '[')
        {
            return WithoutHiddenSuffix(binaryClassName).Replace('.', '/');
        }
        int index = 0;
        while (index < binaryClassName.Length && binaryClassName[index] == '[')
        {
            index++;
        }
        if (index >= binaryClassName.Length || Primitive(binaryClassName[index]))
        {
            return string.Empty;
        }
        if (binaryClassName[index] == 'L')
        {
            int end = binaryClassName.IndexOf(';', index);
            if (end < 0)
            {
                return string.Empty;
            }
            return WithoutHiddenSuffix(binaryClassName[(index + 1)..end]).Replace('.', '/');
        }
        return string.Empty;
    }

    private static string CanonicalClassBody(string body)
    {
        (string head, string suffix) = SplitHiddenSuffix(body);
        return suffix.Length == 0 ? head.Replace('.', '/') : head.Replace('.', '/') + suffix;
    }

    private static string WithoutHiddenSuffix(string name)
    {
        (string head, string suffix) = SplitHiddenSuffix(name);
        return suffix.Length == 0 ? name : head;
    }

    /// <summary>A hidden class ends in <c>.0x</c>, <c>/0x</c> or <c>+0x</c> and hex digits. The suffix is returned as
    /// <c>.0x</c> plus those digits; the head is the class without it.</summary>
    private static (string Head, string Suffix) SplitHiddenSuffix(string name)
    {
        int separator = HiddenSeparatorIndex(name);
        if (separator < 0)
        {
            return (name, string.Empty);
        }
        return (name[..separator], ".0x" + name[(separator + 3)..]);
    }

    private static int HiddenSeparatorIndex(string name)
    {
        int index = name.Length - 1;
        while (index >= 0 && IsHex(name[index]))
        {
            index--;
        }
        if (index < 2 || name[index] is not ('x' or 'X') || name[index - 1] != '0')
        {
            return -1;
        }
        if (name[index - 2] is not ('.' or '/' or '+') || index + 1 >= name.Length)
        {
            return -1;
        }
        return index - 2;
    }

    private static bool IsHex(char c) => c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');

    private static string SimpleName(string slashName)
    {
        int slash = slashName.LastIndexOf('/');
        return slash < 0 ? slashName : slashName[(slash + 1)..];
    }

    private static string StripKotlinLambdaChain(string name)
    {
        const string Mark = "$lambda$";
        while (true)
        {
            int at = name.LastIndexOf(Mark, StringComparison.Ordinal);
            if (at <= 0 || !DigitGroups(name[(at + Mark.Length)..]))
            {
                return name;
            }
            name = name[..at];
        }
    }

    /// <summary>One or more ASCII digit groups separated by '$' (<c>0</c>, <c>0$0</c>, <c>0$0$0</c>), covering both
    /// Kotlin 2.0's <c>$lambda$1$lambda$0</c> and Kotlin 2.3's <c>$lambda$0$0</c>.</summary>
    private static bool DigitGroups(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }
        bool needDigit = true;
        foreach (char c in text)
        {
            if (char.IsAsciiDigit(c))
            {
                needDigit = false;
            }
            else if (c == '$' && !needDigit)
            {
                needDigit = true;
            }
            else
            {
                return false;
            }
        }
        return !needDigit;
    }

    private static string StripAccessAndDefault(string name)
    {
        bool again = true;
        while (again && name.Length > 0)
        {
            again = false;
            const string Defaults = "$default";
            if (name.EndsWith(Defaults, StringComparison.Ordinal) && name.Length > Defaults.Length)
            {
                name = name[..^Defaults.Length];
                again = true;
            }
            const string Access = "access$";
            if (name.StartsWith(Access, StringComparison.Ordinal) && name.Length > Access.Length)
            {
                name = name[Access.Length..];
                again = true;
            }
        }
        return name.Length == 0 ? "access" : name;
    }

    private static bool Primitive(char kind) => kind is 'Z' or 'B' or 'C' or 'S' or 'I' or 'J' or 'F' or 'D' or 'V';

    private static bool Digits(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }
        foreach (char c in text)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }
        return true;
    }
}
