package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.List;
import java.util.Map;
import org.junit.jupiter.api.Test;

/** A compiler's arguments may hold a secret: no record that holds them says them in its words, as a log or an error would show. */
class ProtocolRedactionTest {
    private static final String SECRET = "-Adb.password=hunter2";

    @Test
    void aCompilersArgumentsAreNotInTheWordsOfWhatHoldsThem() {
        Protocol.Compiler compiler = new Protocol.Compiler(null, null, "17", null, null, "UTF-8", List.of(), List.of(), List.of("-parameters", SECRET), null, null,
                List.of(), null, "effective", null);
        Protocol.Compilation compilation = new Protocol.Compilation("compileJava", "java", "jvm", false, List.of("main"), null, ":app:compileJava", List.of(), compiler, null,
                null, null, false);
        Protocol.SourceSet set = new Protocol.SourceSet("app:main", "main", "main", false, List.of(), List.of(), Map.of(), compiler, null, List.of(), List.of(), null);
        Protocol.BuildTarget target = new Protocol.BuildTarget("app", ":", ":app", "app", "/work/app", List.of("java"), null, null, List.of(set), List.of(), List.of(),
                List.of(), List.of(), null, List.of(), List.of(compilation));
        for (Object said : List.of(compiler, compilation, set, target)) {
            assertFalse(said.toString().contains("hunter2"), said.toString());
        }
        assertTrue(compiler.toString().contains("arguments=2 withheld"), compiler.toString());
        assertTrue(compiler.toString().contains("release=17"), compiler.toString());
    }

    /** Kotlin's have two places for one: an argument, and an option of a compiler plugin. */
    @Test
    void kotlinsArgumentsAndPluginOptionsAreNotEither() {
        Protocol.PluginOption option = new Protocol.PluginOption("example.plugin", "password", "hunter2");
        Protocol.KotlinCompiler kotlin = kotlin(List.of("-P", "plugin:example.plugin:password=hunter2"), List.of(option), null);
        Protocol.Compilation compilation = compilation(kotlin, null);
        for (Object said : List.of(option, kotlin, compilation)) {
            assertFalse(said.toString().contains("hunter2"), said.toString());
        }
        assertTrue(kotlin.toString().contains("arguments=2 withheld, pluginOptions=1 withheld"), kotlin.toString());
        assertTrue(kotlin.toString().contains("jvmTarget=17"), kotlin.toString());
    }

    /** Each option says one thing: a value and where it is from, or none and why, the reason beside it. What says another is made by nobody. */
    @Test
    void whatSaysTwoThingsIsNotMade() {
        String json = Host.JSON.toJson(compilation(kotlin(List.of("a"), null, Map.of("jdkRelease", "unsupported")), null));
        for (String[] of : new String[][] {
            {"\"origin\":\"effective\",\"origins\"", "\"origin\":null,\"origins\"", "has its pluginVersion, and does not say from where"},
            {"\"origin\":\"effective\",\"origins\"", "\"origin\":\"unknown\",\"origins\"", "has its settings from what is no origin"},
            {"{\"jdkRelease\":\"unsupported\"}", "{\"jdkRelease\":\"effective\"}", "has no jdkRelease, and says otherwise of where it is from"},
            {"{\"jdkRelease\":\"unsupported\"}", "{\"jvmTarget\":\"unsupported\"}", "has its jvmTarget, and says otherwise of where it is from"},
            {"{\"jdkRelease\":\"unsupported\"}", "{\"jvmTarget\":\"hearsay\"}", "has its jvmTarget, and says otherwise of where it is from"},
            {"{\"jdkRelease\":\"unsupported\"}", "{\"jdkRelease\":\"unknown\"}", "could not have its jdkRelease read, and does not say why"},
            {"{\"jdkRelease\":\"unsupported\"}", "{\"target\":\"declared\"}", "says where an option is from that is none of Kotlin's"}}) {
            String wrong = json.replace(of[0], of[1]);
            assertFalse(wrong.equals(json), of[0]);
            RuntimeException refused = org.junit.jupiter.api.Assertions.assertThrows(RuntimeException.class, () -> Host.JSON.fromJson(wrong, Protocol.Compilation.class), of[2]);
            assertTrue(Problems.say(root(refused)).equals("compilation compileKotlin " + of[2]), () -> Problems.say(root(refused)));
        }
        assertEquals("17", Host.JSON.fromJson(json, Protocol.Compilation.class).kotlin().jvmTarget());
    }

    private static Throwable root(Throwable failure) {
        return failure.getCause() == null ? failure : root(failure.getCause());
    }

    /** A list of too many entries, one with too long an entry and one too many characters in all are each not read, by name, and the rest is. */
    @Test
    void whatIsOverALimitIsNotReadAndSaysSo() {
        List<String> most = java.util.Collections.nCopies(Protocol.MOST_ENTRIES, "a"), more = java.util.Collections.nCopies(Protocol.MOST_ENTRIES + 1, "a");
        String longest = "x".repeat(Protocol.LONGEST_VALUE);
        Protocol.Compilation within = compilation(kotlin(most, List.of(new Protocol.PluginOption("p", "k", "v")), Map.of("jdkRelease", "unsupported")), null);
        assertEquals(most, within.kotlin().arguments());
        assertNull(within.unknown());

        Protocol.Compilation many = compilation(kotlin(more, List.of(), Map.of("jdkRelease", "unsupported")), "its friends could not be read");
        assertNull(many.kotlin().arguments());
        assertEquals(Map.of("jdkRelease", "unsupported", "arguments", "unknown"), many.kotlin().origins());
        assertEquals("its friends could not be read; its arguments has more than 2000 entries, which is not read", many.unknown());
        assertEquals("17", many.kotlin().jvmTarget());

        Protocol.Compilation wide = compilation(kotlin(List.of(longest), List.of(new Protocol.PluginOption("p", "k", longest)), null), null);
        assertEquals(List.of(longest), wide.kotlin().arguments());
        assertNull(wide.kotlin().pluginOptions());
        assertEquals("its pluginOptions has an entry longer than 32768 characters, which is not read", wide.unknown());

        Protocol.Compilation full = compilation(kotlin(java.util.Collections.nCopies(Protocol.LONGEST_LISTS / Protocol.LONGEST_VALUE, longest),
                List.of(new Protocol.PluginOption("p", "k", "v")), null), null);
        assertEquals(32, full.kotlin().arguments().size());
        assertNull(full.kotlin().pluginOptions());
        assertTrue(full.unknown().contains("longer than 1048576 characters"), full.unknown());
        // Read of a build tool's answer, it is held to the same.
        String json = Host.JSON.toJson(compilation(kotlin(List.of(), List.of(), null), null)).replace("\"arguments\":[]", "\"arguments\":[\"" + longest + "y\"]");
        assertNull(Host.JSON.fromJson(json, Protocol.Compilation.class).kotlin().arguments());
    }

    private static Protocol.Compilation compilation(Protocol.KotlinCompiler kotlin, String unknown) {
        return new Protocol.Compilation("compileKotlin", "kotlin", "jvm", false, List.of("main"), null, null, List.of(), null, kotlin, unknown, null, false);
    }

    private static Protocol.KotlinCompiler kotlin(List<String> arguments, List<Protocol.PluginOption> options, Map<String, String> origins) {
        return new Protocol.KotlinCompiler("2.4.21", null, null, "17", null, null, null, null, null, null, null, null, null, null, null, arguments, null, options, null, null,
                null, "effective", origins);
    }
}
