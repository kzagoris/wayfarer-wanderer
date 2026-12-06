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
