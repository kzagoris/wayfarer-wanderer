using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The JUnit source scanner beside <see cref="JunitTestModel"/>, read without a window or Avalonia.</summary>
public sealed class JunitTestDiscoveryTests
{
    [Fact]
    public void FindsJavaTestMethodsWithTheirClassAndLine()
    {
        string text = """
            package example.app;

            public class AppTest {
                @Test
                void runs() {
                }

                @ParameterizedTest
                @ValueSource(ints = { 1, 2 })
                void parameterized(int value) {
                }
            }
            """;

        IReadOnlyList<JunitTestSource> found = JunitTestDiscovery.Scan("app", "AppTest.java", text, kotlin: false);

        Assert.Equal(["example.app.AppTest.runs", "example.app.AppTest.parameterized"], found.Select(test => test.FullName));
        Assert.All(found, test => Assert.Equal("app", test.ModuleId));
        Assert.All(found, test => Assert.Equal("AppTest.java", test.Path));
        Assert.Equal([5, 10], found.Select(test => test.Line));
    }

    [Fact]
    public void FindsKotlinBacktickNamesAndInlineAnnotations()
    {
        string text = """
            package example

            class GreetingTest {
                @Test fun `says hello`() {
                }

                @RepeatedTest(2)
                fun repeats() {
                }
            }
            """;

        IReadOnlyList<JunitTestSource> found = JunitTestDiscovery.Scan("lib", "GreetingTest.kt", text, kotlin: true);

        Assert.Equal(["example.GreetingTest.says hello", "example.GreetingTest.repeats"], found.Select(test => test.FullName));
        Assert.Equal([4, 8], found.Select(test => test.Line));
    }

    [Fact]
    public void IgnoresFakeTestsAndClassesInsideStringsCharsAndComments()
    {
        string java = """
            package demo;

            class Real {
                String text = "@Test void fake() {} class Fake {";
                char brace = '{';
                // @Test void commented() {}
                /* class Blocked { @Test void blocked() {} } */
                /*
                 * @Test
                 * void alsoCommented() {}
                 */
                @Test void real() { }
            }
            """;

        IReadOnlyList<JunitTestSource> methods = JunitTestDiscovery.Scan("app", "Real.java", java, kotlin: false);
        JunitTestSource only = Assert.Single(methods);
        Assert.Equal("demo.Real.real", only.FullName);
        Assert.Equal(["demo.Real"], JunitTestDiscovery.ScanClasses("app", "Real.java", java, kotlin: false).Select(c => c.ClassName));

        string kotlin = string.Join("\n",
            "package demo",
            "",
            "class Real {",
            "    val text = \"\"\"",
            "        @Test fun fake() {}",
            "        class Fake {",
            "    \"\"\"",
            "    @Test fun real() { }",
            "}");
        IReadOnlyList<JunitTestSource> kotlinMethods = JunitTestDiscovery.Scan("app", "Real.kt", kotlin, kotlin: true);
        Assert.Equal(["demo.Real.real"], kotlinMethods.Select(m => m.FullName));
    }

    [Fact]
    public void FindsClassesWhoseBraceIsOnTheFollowingLine()
    {
        string java = """
            package demo;

            class AllmanTest
            {
                @Test void runs() { }
                @Test void other() { }
            }

            class After {
                @Test void after() { }
            }
            """;
        Assert.Equal(
            [("demo.AllmanTest", "runs"), ("demo.AllmanTest", "other"), ("demo.After", "after")],
            JunitTestDiscovery.Scan("app", "AllmanTest.java", java, kotlin: false).Select(m => (m.ClassName, m.MethodName)).ToArray());
        Assert.Equal(
            ["demo.AllmanTest", "demo.After"],
            JunitTestDiscovery.ScanClasses("app", "AllmanTest.java", java, kotlin: false).Select(c => c.ClassName));

        string multiLineSuper = """
            package demo;

            class ChildTest extends BaseTest
                implements Marker {
                @Test void runs() { }
            }
            """;
        Assert.Equal(
            ["demo.ChildTest.runs"],
            JunitTestDiscovery.Scan("app", "ChildTest.java", multiLineSuper, kotlin: false).Select(m => m.FullName));
    }

    [Fact]
    public void CapitalizesKotlinFacadeClassNames()
    {
        const string text = """
            package demo

            fun main() {
            }
            """;
        Assert.Equal(
            ["demo.AppKt"],
            JunitTestDiscovery.ScanMains("app", "app.kt", text, kotlin: true).Select(m => m.ClassName));
        Assert.Equal(
            ["demo.My_appKt"],
            JunitTestDiscovery.ScanMains("app", "my-app.kt", text, kotlin: true).Select(m => m.ClassName));
        Assert.Equal("AppKt", JunitTestDiscovery.KotlinFacadeClassName("app"));
        Assert.Equal("My_appKt", JunitTestDiscovery.KotlinFacadeClassName("my-app"));
    }

    [Fact]
    public void IgnoresCommentedOutTests()
    {
        string text = """
            package example

            class SkippedTest {
                // @Test
                // void commented() { }

                @Test
                void runs() { }
            }
            """;

        JunitTestSource only = Assert.Single(JunitTestDiscovery.Scan("app", "SkippedTest.java", text, kotlin: false));
        Assert.Equal("example.SkippedTest.runs", only.FullName);
    }
}
