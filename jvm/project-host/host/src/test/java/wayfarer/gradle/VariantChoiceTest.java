package wayfarer.gradle;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTimeout;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.time.Duration;
import java.util.Collection;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.function.Consumer;
import org.junit.jupiter.api.Test;

/** Which variant of each Android module is read, of modules by hand. */
class VariantChoiceTest {
    /** A module and, by its variant, what Gradle resolves for it; {@code failure} is what resolving comes to. */
    private record Module(String path, boolean application, Set<String> variants, String unread, Map<String, Map<String, String>> main, Map<String, Map<String, String>> test,
            Exception failure) implements VariantChoice.Module {
        @Override
        public Set<String> uses(boolean tests) {
            Set<String> used = new LinkedHashSet<>();
            (tests ? test : main).values().forEach(each -> used.addAll(each.keySet()));
            return used;
        }

        @Override
        public Map<String, String> resolved(String variant, boolean tests) throws Exception {
            if (failure != null) {
                throw failure;
            }
            return (tests ? test : main).getOrDefault(variant, Map.of());
        }
    }

    private static Module app(String path, List<String> variants, Map<String, Map<String, String>> uses) {
        return new Module(path, true, new LinkedHashSet<>(variants), null, uses, Map.of(), null);
    }

    private static Module library(String path, Map<String, Map<String, String>> uses) {
        return new Module(path, false, new LinkedHashSet<>(List.of("debug", "release")), null, uses, Map.of(), null);
    }

    private static final List<String> FOUR = List.of("freeDebug", "freeRelease", "paidDebug", "paidRelease");

    private static Module shop() {
        Map<String, Map<String, String>> uses = new LinkedHashMap<>();
        FOUR.forEach(name -> uses.put(name, Map.of(":library", name.endsWith("Debug") ? "debug" : "release")));
        return app(":app", FOUR, uses);
    }

    private static String said(Collection<Module> modules, String asked, String by, String... failed) {
        Map<String, VariantChoice.Chosen> chosen = VariantChoice.of(modules, asked == null ? null : new VariantChoice.Asked(asked, by, null), true, List.of(failed));
        assertEquals(modules.size(), chosen.size());
        StringBuilder all = new StringBuilder();
        new TreeMap<>(chosen).forEach((path, one) -> all.append(path).append(' ').append(one.variant).append(' ').append(one.by).append(' ').append(one.asked)
                .append(one.unselected == null ? "" : " " + one.unselected).append(one.absent ? " (absent)" : "").append('\n'));
        return all.toString();
    }

    /** In whatever order the plugins were applied. */
    private static void both(String expected, String asked, Module... modules) {
        List<Module> given = List.of(modules);
        assertEquals(expected, said(given, asked, "request"));
        assertEquals(expected, said(given.reversed(), asked, "request"));
    }

    @Test
    void aNameIsAnApplicationsAndTheLibraryFollows() {
        both(":app freeDebug inferred null\n:library debug effective null\n", null, shop(), library(":library", Map.of()));
        both(":app paidRelease declared request\n:library release effective null\n", "paidRelease", shop(), library(":library", Map.of()));
        String none = " null null request no variant is called release: there are freeDebug, freeRelease, paidDebug, paidRelease (absent)\n";
        both(":app" + none + ":library" + none, "release", shop(), library(":library", Map.of()));
        // Of a build with none it is a library's.
        both(":library release declared request\n", "release", library(":library", Map.of()));
        assertTrue(said(List.of(shop()), "gone", "environment").contains("no variant is called gone, which LSP_ANDROID_VARIANT asks for: there are"));
        // What is no name says nothing of whether there is one.
        VariantChoice.Chosen refused = VariantChoice.of(List.of(shop()), new VariantChoice.Asked(null, "request", "it is empty"), true, List.of()).get(":app");
        assertEquals("it is empty", refused.unselected);
        assertFalse(refused.absent);
    }

    @Test
    void twoThatUseItInDifferentVariantsLeaveItWithNone() {
        Module one = app(":one", List.of("debug"), Map.of("debug", Map.of(":library", "debug", ":other", "debug"))),
                two = app(":two", List.of("only"), Map.of("only", Map.of(":library", "release", ":other", "debug")));
        String said = said(List.of(one, two, library(":library", Map.of()), library(":other", Map.of())), null, null);
        assertTrue(said.contains(":library null null null it is used in more than one variant: debug by :one, release by :two\n"), said);
        assertTrue(said.contains(":other debug effective null\n"), said);
    }

    @Test
    void whatCannotBeAskedIsNeverGuessed() {
        for (Exception failure : List.of(new IllegalStateException("hunter2"), new KotlinCompiles.Unread("this Gradle does not give a project's lock"))) {
            Module app = new Module(":app", true, Set.of("debug"), null, Map.of("debug", Map.of(":library", "debug")), Map.of(), failure);
            String said = said(List.of(app, library(":library", Map.of("debug", Map.of(":below", "debug"))), library(":below", Map.of()), library(":free", Map.of())), null, null);
            assertTrue(said.contains(":app debug inferred null\n"), said);
            assertTrue(said.contains(":library null null null which variant of it :app is compiled with is not known: it could not be asked ("), said);
            assertTrue(said.contains(":below null null null which variant of it :library is compiled with is not known"), said);
            assertTrue(said.contains(":free debug inferred null\n"), said);
            assertFalse(said.contains("hunter2"), said);
        }
        Map<String, String> unknown = new LinkedHashMap<>();
        unknown.put(":library", null);
        String said = said(List.of(app(":app", List.of("debug"), Map.of("debug", unknown)), library(":library", Map.of())), null, null);
        assertTrue(said.contains(":library null null null which variant of it :app is compiled with is not known: Gradle names one"), said);
    }

    /** A project whose script is wrong may use any library: of one that no other uses nothing is guessed, and what is asked for may be a variant of it. */
    @Test
    void whatCouldNotBeConfiguredMayUseAnything() {
        Module used = library(":used", Map.of()), free = library(":free", Map.of()),
                other = app(":other", List.of("debug"), Map.of("debug", Map.of(":used", "debug")));
        String none = ":free null null null whether what could not be configured is compiled with a variant of it is not known: :app\n";
        for (String asked : new String[] {null, "paidRelease", "release"}) {
            String said = said(List.of(used, free, other), asked, "request", ":app");
            assertTrue(said.contains(none), said);
            assertTrue(said.contains(":other debug inferred null\n"), said);
            // What one that is read is compiled with is known all the same.
            assertTrue(said.contains(":used debug effective null\n"), said);
        }
        assertTrue(said(List.of(free), "release", "request", ":app").contains(none));
    }

    /** A module for tests uses what it tests, whose tests use it: the application's variant goes through. */
    @Test
    void aCircleByTestsIsTheApplicationsVariantAllTheSame() {
        Module core = new Module(":core", false, Set.of("debug", "release"), null, Map.of(), Map.of("release", Map.of(":testing", "release"), "debug", Map.of(":testing", "debug")), null);
        Module testing = library(":testing", Map.of("release", Map.of(":core", "release"), "debug", Map.of(":core", "debug")));
        both(":app release declared request\n:core release effective null\n:testing release effective null\n", "release",
                app(":app", List.of("debug", "release"), Map.of("release", Map.of(":core", "release"), "debug", Map.of(":core", "debug"))), core, testing);
    }

    @Test
    void theLockIsHeldOrNothingIsDone() throws Exception {
        assertEquals("done", StateLock.holding(new Locked(), () -> "done"));
        int[] tried = {0};
        for (Object project : List.of(new Unlocked(), new Refusing())) {
            assertThrows(Exception.class, () -> StateLock.holding(project, () -> tried[0]++));
        }
        assertEquals(0, tried[0]);
    }

    public static final class Locked {
        public Object getOwner() {
            return this;
        }

        public void applyToMutableState(Consumer<Object> action) {
            action.accept(this);
        }
    }

    public static final class Unlocked {
        public Object getOwner() {
            return this;
        }
    }

    public static final class Refusing {
        public Object getOwner() {
            return this;
        }

        public void applyToMutableState(Consumer<Object> action) {
            throw new IllegalStateException("no");
        }
    }

    @Test
    void aNameIsLettersDigitsAndUnderscores() {
        assertTrue(VariantChoice.isName("free_Debug2"));
        for (String word : List.of("", "2free", "_free", "free-debug", "https://me:hunter2@host", "a".repeat(201), "free debug")) {
            assertFalse(VariantChoice.isName(word), word);
        }
    }

    @Test
    void wordsLoseWhatMayBeASecret() {
        assertEquals("Could not GET 'https://host/x' with -Ppassword=(withheld) -Dnpm.auth=(withheld) and api.key: (withheld)",
                Redaction.of("Could not GET 'https://me:hunter2@host/x?token=hunter2' with -Ppassword=hunter2 -Dnpm.auth=hunter2 and api.key: hunter2"));
        assertEquals("curl --auth-token (withheld) -v with (withheld) as Bearer (withheld)",
                Redaction.of("curl --auth-token hunter2 -v with ghp_hunter2ABCDEFGH01234 as Bearer hunter2"));
        String plain = "a missing key: name2, token recognition error at: '#1a2b3c4', KeyStore: store1.jks, task ':signingKey' of com.auth0:java-jwt:4.4.0, "
                + "primary key = customer_id2, --tests Login2Test, password: must have 8 characters, https://docs.example.org/guide.html#sec, -Drevision=3.1.42";
        assertEquals(plain, Redaction.sure(plain));
        assertEquals("-Dpassword=(withheld) --db-password=(withheld) Authorization: Basic (withheld) https://host/x api-key = (withheld)",
                Redaction.sure("-Dpassword=hunter --db-password='hunter two' Authorization: Basic hunter https://me:hunter2@host/x?sig=hunter2 api-key = hunter2"));
        // As they were before a token or an option's value was looked for, but for the secret.
        assertEquals("primary key = (withheld), --tests Login2Test, the bearer scheme, --password is missing", Redaction.of("primary key = id, --tests Login2Test, the bearer scheme, --password is missing"));
        for (String part : new String[] {"x", "key", "-token", "a://", "://a:", "-P.", "a?token", "eyJabcdefgh-"}) {
            String all = part.repeat(200_000 / part.length()) + " password=";
            assertTimeout(Duration.ofSeconds(5), () -> assertEquals(true, Redaction.of(all + "hunter2").endsWith(" password=(withheld)")));
        }
        assertEquals("--password is missing; --token-file is too", Redaction.of("--password is missing; --token-file is too"));
        assertEquals("Configure project :app, commons-io:commons-io:2.16.1 at 12:30", Redaction.of("Configure project :app, commons-io:commons-io:2.16.1 at 12:30"));
        assertEquals(Redaction.LONGEST, Redaction.message("x".repeat(100_000)).length());
    }
}
