using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

public sealed class JvmProfiledNamesTests
{
    [Theory]
    [InlineData("(Ljava/lang/String;I)V", "(String, int)")]
    [InlineData("()V", "()")]
    [InlineData("(ZBCSIFJD)V", "(boolean, byte, char, short, int, float, long, double)")]
    [InlineData("([I)V", "(int[])")]
    [InlineData("([[Ljava/lang/Object;)Ljava/lang/String;", "(Object[][])")]
    [InlineData("(Ljava/lang/Thread$State;)V", "(Thread.State)")]
    [InlineData("(IILjava/lang/Object;)I", "(int, int, Object)")]
    public void FormatsMethodDescriptorsAsJavaSource(string descriptor, string shown)
    {
        Assert.Equal(shown, JvmProfiledNames.FormatDescriptor(descriptor));
    }

    [Theory]
    [InlineData("[I", "int[]")]
    [InlineData("[[Ljava/lang/Object;", "Object[][]")]
    [InlineData("[[[B", "byte[][][]")]
    [InlineData("Z", "boolean")]
    [InlineData("B", "byte")]
    [InlineData("C", "char")]
    [InlineData("S", "short")]
    [InlineData("I", "int")]
    [InlineData("J", "long")]
    [InlineData("F", "float")]
    [InlineData("D", "double")]
    [InlineData("V", "void")]
    [InlineData("Ljava/util/Map$Entry;", "Map.Entry")]
    public void FormatsTypeDescriptors(string descriptor, string shown)
    {
        Assert.Equal(shown, JvmProfiledNames.FormatType(descriptor));
    }

    [Theory]
    [InlineData("(")]
    [InlineData("(V)V")]
    [InlineData("(Ljava/lang/String)V")]
    [InlineData("[")]
    [InlineData("[V")]
    [InlineData("X")]
    [InlineData("()")]
    public void ABrokenDescriptorIsRefused(string descriptor)
    {
        if (descriptor.StartsWith('('))
        {
            Assert.Throws<ArgumentException>(() => JvmProfiledNames.FormatDescriptor(descriptor));
        }
        else
        {
            Assert.Throws<ArgumentException>(() => JvmProfiledNames.FormatType(descriptor));
        }
    }

    [Fact]
    public void NamesAKotlinFileALambdaADefaultAndAnInlineFrame()
    {
        JvmMethodId defaults = new(0, "com/example/SampleKt", "compute$default", "(IILjava/lang/Object;)I");
        JvmMethodId coroutine = new(0, "com/example/SampleKt$work$1", "invokeSuspend", "(Ljava/lang/Object;)Ljava/lang/Object;");
        JvmMethodId lambda = new(0, "app/Main", "lambda$total$0", "()V");
        JvmMethodId inline = new(0, "com/example/SampleKt$work$$inlined$map$1", "invoke", "()V");
        JvmMethodId smap = new(0, "com/example/SampleKt", "map$inlined$forEach$1", "()V");

        Assert.Equal("total", JvmProfiledNames.DisplayMethodName("lambda$total$0"));
        Assert.Equal("lambda", JvmProfiledNames.DisplayMethodName("lambda$0"));
        Assert.Equal("compute", JvmProfiledNames.DisplayMethodName("compute$default"));
        Assert.Equal("invokeSuspend", JvmProfiledNames.DisplayMethodName("invokeSuspend"));
        Assert.Equal("map", JvmProfiledNames.DisplayMethodName("map$inlined$forEach$1"));
        Assert.Equal("hidden", JvmProfiledNames.DisplayMethodName("access$hidden"));
        Assert.Equal("compute", JvmProfiledNames.DisplayMethodName("access$compute$default"));
        Assert.Equal("main", JvmProfiledNames.DisplayMethodName("main$lambda$0"));
        Assert.Equal("compute", JvmProfiledNames.DisplayMethodName("compute$lambda$1$lambda$0"));
        Assert.Equal("compute", JvmProfiledNames.DisplayMethodName("compute$lambda$0$0"));
        Assert.Equal("compute", JvmProfiledNames.DisplayMethodName("compute$lambda$0$0$0"));
        Assert.Equal("<init>", JvmProfiledNames.DisplayMethodName("lambda$new$0"));
        Assert.Equal("<clinit>", JvmProfiledNames.DisplayMethodName("lambda$static$0"));
        Assert.Equal("<init>", JvmProfiledNames.DisplayMethodName("<init>"));
        Assert.Equal("<clinit>", JvmProfiledNames.DisplayMethodName("<clinit>"));

        Assert.True(JvmProfiledNames.IsKotlinFileFacade("com/example/SampleKt"));
        Assert.True(JvmProfiledNames.IsKotlinFileFacade(coroutine.BinaryClassName));
        Assert.False(JvmProfiledNames.IsKotlinFileFacade("com/example/Market"));
        Assert.True(JvmProfiledNames.IsJavaLambda(lambda.MethodName));
        Assert.True(JvmProfiledNames.IsKotlinLambda("compute$lambda$0"));
        Assert.True(JvmProfiledNames.IsKotlinLambda("compute$lambda$1$lambda$0"));
        Assert.True(JvmProfiledNames.IsKotlinLambda("compute$lambda$0$0"));
        Assert.True(JvmProfiledNames.IsKotlinLambda("compute$lambda$0$0$0"));
        Assert.False(JvmProfiledNames.IsKotlinLambda("compute$lambda$0$"));
        Assert.False(JvmProfiledNames.IsKotlinLambda(lambda.MethodName));
        Assert.False(JvmProfiledNames.IsJavaLambda("compute$lambda$0"));
        Assert.True(JvmProfiledNames.IsSyntheticFrame(new JvmMethodId(0, "com/example/SampleKt", "compute$lambda$0", "()V")));
        Assert.True(JvmProfiledNames.IsSyntheticFrame(new JvmMethodId(0, "com/example/SampleKt", "compute$lambda$0$0", "()V")));
        Assert.False(JvmProfiledNames.IsSyntheticFrame(new JvmMethodId(0, "com/example/SampleKt", "compute$app_main", "()I")));
        Assert.True(JvmProfiledNames.IsKotlinDefault(defaults.MethodName));
        Assert.True(JvmProfiledNames.IsKotlinCoroutine(coroutine.MethodName));
        Assert.True(JvmProfiledNames.IsInlineOrSmapFrame(inline));
        Assert.True(JvmProfiledNames.IsInlineOrSmapFrame(smap));
        Assert.True(JvmProfiledNames.IsSyntheticFrame(defaults));
        Assert.True(JvmProfiledNames.IsSyntheticFrame(lambda));
        Assert.False(JvmProfiledNames.IsSyntheticFrame(new JvmMethodId(0, "app/Main", "main", "([Ljava/lang/String;)V")));

        Assert.Equal("SampleKt.compute(int, int, Object)", JvmProfiledNames.MethodSignature(defaults));
        Assert.Equal("Main.total()", JvmProfiledNames.MethodSignature(lambda));
    }

    [Fact]
    public void ShortClassPackageAndLibraryFrames()
    {
        Assert.Equal("String", JvmProfiledNames.ShortClassName("java/lang/String"));
        Assert.Equal("String", JvmProfiledNames.ShortClassName("java.lang.String"));
        Assert.Equal("Outer.Inner", JvmProfiledNames.ShortClassName("com/example/Outer$Inner"));
        Assert.Equal("int[]", JvmProfiledNames.ShortClassName("[I"));
        Assert.Equal("Object[][]", JvmProfiledNames.ShortClassName("[[Ljava/lang/Object;"));
        Assert.Equal("B", JvmProfiledNames.ShortClassName("B"));
        Assert.Equal("(B, A, int)", JvmProfiledNames.FormatDescriptor("(LB;LA;I)V"));
        Assert.Equal("byte[]", JvmProfiledNames.ShortClassName("[B"));
        Assert.Equal("B[]", JvmProfiledNames.ShortClassName("[LB;"));
        Assert.Equal("byte[]", JvmProfiledNames.FormatType("[B"));
        Assert.Equal("RecordFixtures.Lambda", JvmProfiledNames.ShortClassName("RecordFixtures$$Lambda/0x000000006e041800"));
        Assert.Equal("RecordFixtures.Lambda", JvmProfiledNames.ShortClassName("RecordFixtures$$Lambda.0x000000006e041800"));
        Assert.Equal(string.Empty, JvmProfiledNames.PackageName("RecordFixtures$$Lambda.0x000000006e041800"));
        Assert.Equal("LambdaForm.DMH", JvmProfiledNames.ShortClassName("java.lang.invoke.LambdaForm$DMH/0x0000000800001000"));
        Assert.Equal("java.lang.invoke", JvmProfiledNames.PackageName("java.lang.invoke.LambdaForm$DMH/0x0000000800001000"));
        Assert.Equal("LambdaForm.MH", JvmProfiledNames.ShortClassName("java.lang.invoke.LambdaForm$MH/0x000000006e0c9000"));
        Assert.True(JvmProfiledNames.IsLibraryFrame("java.lang.invoke.LambdaForm$DMH/0x0000000800001000"));
        Assert.Equal("Proxy1", JvmProfiledNames.ShortClassName("$Proxy1"));
        Assert.Equal("Proxy1", JvmProfiledNames.ShortClassName("com/sun/proxy/$Proxy1"));
        Assert.Equal("SampleKt.work.inlined.map.1", JvmProfiledNames.ShortClassName("com/example/SampleKt$work$$inlined$map$1"));
        Assert.Equal("java.lang", JvmProfiledNames.PackageName("java/lang/String"));
        Assert.Equal("java.util", JvmProfiledNames.PackageName("[Ljava/util/List;"));
        Assert.Equal(string.Empty, JvmProfiledNames.PackageName("SampleKt"));
        Assert.Equal(string.Empty, JvmProfiledNames.PackageName("[I"));

        Assert.True(JvmProfiledNames.IsLibraryFrame("java/lang/String"));
        Assert.True(JvmProfiledNames.IsLibraryFrame("java.lang.String"));
        Assert.True(JvmProfiledNames.IsLibraryFrame("javax/swing/JButton"));
        Assert.True(JvmProfiledNames.IsLibraryFrame("jdk/internal/misc/Unsafe"));
        Assert.True(JvmProfiledNames.IsLibraryFrame("sun/misc/Unsafe"));
        Assert.True(JvmProfiledNames.IsLibraryFrame("com/sun/proxy/$Proxy1"));
        Assert.True(JvmProfiledNames.IsLibraryFrame("kotlin/collections/CollectionsKt"));
        Assert.True(JvmProfiledNames.IsLibraryFrame("kotlinx/coroutines/BuildersKt"));
        Assert.True(JvmProfiledNames.IsLibraryFrame("org/jetbrains/kotlin/ir/IrElement"));
        Assert.False(JvmProfiledNames.IsLibraryFrame("com/example/App"));
        Assert.False(JvmProfiledNames.IsLibraryFrame("javafx/scene/Node"));
    }

    [Fact]
    public void ABrokenNativeDescriptorIsShownWithoutThrowing()
    {
        Assert.False(JvmProfiledNames.TryFormatDescriptor("()L;", out string formatted));
        Assert.Equal(string.Empty, formatted);
        Assert.False(JvmProfiledNames.TryFormatDescriptor(null, out _));
        Assert.Throws<ArgumentException>(() => JvmProfiledNames.FormatDescriptor("()L;"));
        Assert.True(JvmProfiledNames.TryFormatDescriptor("()V", out string empty));
        Assert.Equal("()", empty);

        JvmMethodId native = new(0, null, "clock_gettime", "()L;");
        Assert.Equal(string.Empty, native.BinaryClassName);
        Assert.Equal("clock_gettime", JvmProfiledNames.MethodSignature(native));
        Assert.Equal(string.Empty, JvmProfiledNames.ShortClassName(native.BinaryClassName));
        Assert.Equal(string.Empty, JvmProfiledNames.PackageName(native.BinaryClassName));
        Assert.False(JvmProfiledNames.IsLibraryFrame(native.BinaryClassName));
        Assert.False(JvmProfiledNames.IsKotlinFileFacade(native.BinaryClassName));
        Assert.False(JvmProfiledNames.IsLibraryFrame("[Lx"));
        Assert.Equal(string.Empty, JvmProfiledNames.PackageName("[Lx"));
        Assert.Equal(string.Empty, JvmProfiledNames.MethodSignature(default));
        JvmMethodId named = new(0, "lib/Unknown", "clock_gettime", "()L;");
        Assert.Equal("Unknown.clock_gettime", JvmProfiledNames.MethodSignature(named));
        Assert.Equal(native, new JvmMethodId(0, "  ", "clock_gettime", "()L;"));
    }
}
