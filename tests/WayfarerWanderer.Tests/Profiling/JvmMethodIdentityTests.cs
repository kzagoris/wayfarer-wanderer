using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

public sealed class JvmMethodIdentityTests
{
    [Fact]
    public void MethodIdentityIgnoresTheLine()
    {
        JvmMethodId method = new(0, "com/example/SampleKt", "compute$default", "(IILjava/lang/Object;)I");
        JvmMethodId again = new(0, "com/example/SampleKt", "compute$default", "(IILjava/lang/Object;)I");
        JvmExecutionLocation one = new(method, 10, 4, "Sample.kt");
        JvmExecutionLocation other = new(again, 18, 20, "Sample.kt");

        Assert.Equal(method, again);
        Assert.Equal(one.Method, other.Method);
        Assert.NotEqual(one, other);
        Assert.NotEqual(method, method with { ClassLoaderId = 2 });
        Assert.NotEqual(method, method with { MethodName = "compute" });
    }

    [Fact]
    public void ALocationRemembersAnUnknownLineWithoutBecomingTheMethod()
    {
        JvmMethodId method = new(1, "app/Main", "main", "([Ljava/lang/String;)V");
        JvmExecutionLocation unknown = new(method, JvmExecutionLocation.UnknownLine, JvmExecutionLocation.UnknownBytecode, null);
        Assert.Equal(-1, unknown.Line);
        Assert.Null(unknown.SourceFile);
        Assert.Equal(method, unknown.Method);
        Assert.Throws<ArgumentOutOfRangeException>(() => new JvmExecutionLocation(method, -2, 0, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new JvmExecutionLocation(method, 1, -2, null));
    }

    [Theory]
    [InlineData("a/B", "", "()V")]
    [InlineData("a/B", "m", " ")]
    [InlineData("a/B", "m", null)]
    public void AMethodNeedsANameAndADescriptor(string? type, string? name, string? descriptor)
    {
        Assert.ThrowsAny<ArgumentException>(() => new JvmMethodId(0, type, name!, descriptor!));
    }

    [Fact]
    public void DottedAndSlashedNamesAreOneMethodIncludingHiddenClasses()
    {
        Assert.Equal(new JvmMethodId(0, "a.B", "m", "()V"), new JvmMethodId(0, "a/B", "m", "()V"));
        Assert.Equal(new JvmMethodId(0, "com.example.Outer$Inner", "m", "()V"), new JvmMethodId(0, "com/example/Outer$Inner", "m", "()V"));
        Assert.Equal(new JvmMethodId(0, "[Ljava.lang.String;", "m", "()V"), new JvmMethodId(0, "[Ljava/lang/String;", "m", "()V"));
        Assert.Equal("[Ljava/lang/String;", new JvmMethodId(0, "[Ljava.lang.String;", "m", "()V").BinaryClassName);

        JvmMethodId dotted = new(0, "a.B$$Lambda.0x1234", "m", "()V");
        JvmMethodId slashed = new(0, "a/B$$Lambda.0x1234", "m", "()V");
        JvmMethodId separator = new(0, "a/B$$Lambda/0x1234", "m", "()V");
        JvmMethodId plus = new(0, "a.B$$Lambda+0x1234", "m", "()V");
        Assert.Equal("a/B$$Lambda.0x1234", dotted.BinaryClassName);
        Assert.Equal(dotted, slashed);
        Assert.Equal(dotted, separator);
        Assert.Equal(dotted, plus);
        Assert.Equal(
            new JvmMethodId(0, "RecordFixtures$$Lambda/0x000000006e041800", "m", "()V"),
            new JvmMethodId(0, "RecordFixtures$$Lambda.0x000000006e041800", "m", "()V"));
        Assert.Equal(
            "java/lang/invoke/LambdaForm$DMH.0x0000000800001000",
            new JvmMethodId(0, "java.lang.invoke.LambdaForm$DMH/0x0000000800001000", "m", "()V").BinaryClassName);

        JvmMethodId method = new(0, "java.lang.String", "length", "()I");
        Assert.Equal(method, method with { BinaryClassName = "java/lang/String" });
        JvmExecutionLocation one = new(method, 3, 0, "String.java");
        JvmExecutionLocation other = new(method, 9, 0, "String.java");
        Assert.Equal(one.Method, other.Method);
        Assert.NotEqual(one, other);
        Assert.Throws<ArgumentException>(() => method with { MethodName = " " });
    }
}
