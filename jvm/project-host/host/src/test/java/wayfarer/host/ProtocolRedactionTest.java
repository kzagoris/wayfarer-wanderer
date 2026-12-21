package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertFalse;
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
        Protocol.Compilation compilation = new Protocol.Compilation("compileJava", "java", "jvm", false, List.of("main"), null, ":app:compileJava", List.of(), compiler,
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
}
