namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>One JVM method, as a call tree, a flame graph and a hot-spot list merge it. The line it ran on is not part
/// of it: two samples of the same method on different lines are the same method
/// (<see cref="JvmExecutionLocation"/> keeps the line). The class is stored in internal form
/// (<c>java/lang/String</c>); a dotted name and a slashed name are one method. A native frame whose library is unknown
/// has an empty class. Callers set these through the constructor or <c>with</c>; each setter checks again, so a
/// <c>with</c> cannot skip the check.</summary>
public readonly record struct JvmMethodId
{
    public JvmMethodId(long classLoaderId, string? binaryClassName, string methodName, string descriptor)
    {
        this = default;
        ClassLoaderId = classLoaderId;
        BinaryClassName = binaryClassName ?? string.Empty;
        MethodName = methodName;
        Descriptor = descriptor;
    }

    /// <summary>The loader that defined the class, or 0 for the bootstrap loader.</summary>
    public long ClassLoaderId { get; init; }

    /// <summary>The class in internal form (<c>java/lang/String</c>), or empty when the frame names none.</summary>
    public string BinaryClassName
    {
        get => binaryClassName ?? string.Empty;
        init => binaryClassName = JvmProfiledNames.CanonicalBinaryClassName(value);
    }

    /// <summary>The method's name, as the class file spells it (<c>compute$default</c>, <c>lambda$total$0</c>).</summary>
    public string MethodName
    {
        get => methodName ?? string.Empty;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            methodName = value;
        }
    }

    /// <summary>The method descriptor (<c>(Ljava/lang/String;I)V</c>). A native frame may carry one that does not parse
    /// (<c>()L;</c>); it is kept as recorded.</summary>
    public string Descriptor
    {
        get => descriptor ?? string.Empty;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            descriptor = value;
        }
    }

    private readonly string binaryClassName = "";

    private readonly string methodName = "";

    private readonly string descriptor = "";
}

/// <summary>Where one sample ran: the method, and the line, bytecode index and source file to open. Equality includes
/// the line, so two lines of one method stay two locations while their <see cref="JvmMethodId"/> stays one.</summary>
public readonly record struct JvmExecutionLocation
{
    /// <summary>A frame that recorded no line.</summary>
    public const int UnknownLine = -1;

    /// <summary>A frame that recorded no bytecode index.</summary>
    public const int UnknownBytecode = -1;

    public JvmExecutionLocation(JvmMethodId method, int line, int bytecodeIndex, string? sourceFile)
    {
        this = default;
        Method = method;
        Line = line;
        BytecodeIndex = bytecodeIndex;
        SourceFile = sourceFile;
    }

    /// <summary>The method that ran.</summary>
    public JvmMethodId Method { get; init; }

    /// <summary>The source line, or <see cref="UnknownLine"/> where the frame has none.</summary>
    public int Line
    {
        get => line;
        init
        {
            if (value < UnknownLine)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            line = value;
        }
    }

    /// <summary>The bytecode index, or <see cref="UnknownBytecode"/> where the frame has none.</summary>
    public int BytecodeIndex
    {
        get => bytecodeIndex;
        init
        {
            if (value < UnknownBytecode)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            bytecodeIndex = value;
        }
    }

    /// <summary>The source file the class named, or null where it named none.</summary>
    public string? SourceFile { get; init; }

    private readonly int line = UnknownLine;

    private readonly int bytecodeIndex = UnknownBytecode;
}
