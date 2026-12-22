package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.function.Executable;
import org.junit.jupiter.api.io.TempDir;

/** The golden examples the C# client's tests read too: each reads into the host's records and writes back the same. */
class ProtocolExamplesTest {
    static final Path EXAMPLES = Path.of(System.getProperty("wayfarer.protocolExamples"));

    @Test
    void repliesRoundTripThroughTheRecords() throws IOException {
        roundTrip("ready.json", "result", Protocol.Ready.class);
        roundTrip("partial-target.json", "partial", Protocol.TargetEvaluated.class);
        roundTrip("partial-target-multiplatform.json", "partial", Protocol.TargetEvaluated.class);
        roundTrip("partial-target-android.json", "partial", Protocol.TargetEvaluated.class);
        roundTrip("partial-step.json", "partial", Protocol.StepTaken.class);
        roundTrip("partial-output.json", "partial", Protocol.OutputLine.class);
        roundTrip("result-import.json", "result", Protocol.WorkspaceResult.class);
    }

    @Test
    void requestsRead() throws IOException {
        Protocol.Request request = Host.JSON.fromJson(Files.readString(EXAMPLES.resolve("request-import.json")), Protocol.Request.class);
        Protocol.ImportParams params = Host.read(request, Protocol.ImportParams.class);
        assertEquals("/work/layouts", params.folder());
        assertEquals(12, params.generation());
        assertEquals("-slow", params.mavenProfiles().get(0));
        assertEquals("temurin-24", params.jdks().get(0).name());
        assertEquals(24, params.jdks().get(0).feature());
        assertEquals(new Protocol.Requirement("temurin-24", 24, "temurin", "project"), params.jdkRequired());
        assertEquals("/libs", params.pathVariables().get("SHARED_LIBS"));
        assertEquals("Shared", params.globalLibraries().get(0).name());
        assertEquals("paidRelease", params.androidVariant());
        assertNull(params.androidVariantProblem());
        Protocol.Request cancel = Host.JSON.fromJson(Files.readString(EXAMPLES.resolve("request-cancel.json")), Protocol.Request.class);
        assertEquals(7, Host.read(cancel, Protocol.CancelParams.class).request());
    }

    @Test
    void theHostAnswersPingAndAnErrorAsTheExamplesSay() throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        Host host = new Host(new Replies(out), Methods.standard(false));
        String input = Files.readString(EXAMPLES.resolve("request-ping.json"));
        host.run(new java.io.StringReader(input));
        JsonElement expected = JsonParser.parseString(Files.readString(EXAMPLES.resolve("result-ping.json")));
        assertEquals(expected, JsonParser.parseString(out.toString(StandardCharsets.UTF_8).strip()));
    }

    /** A request too long to be read, or one that is none, is answered by the id it starts with, and the next is read. */
    @Test
    void aRequestThatCannotBeReadIsAnsweredAndTheNextIsToo() {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        String ping = "{\"id\":9,\"method\":\"ping\",\"params\":{}}";
        new Host(new Replies(out), Methods.standard(false), 100).run(new java.io.StringReader(
                "{\"id\":7,\"method\":\"import\",\"params\":{\"folder\":\"" + "x".repeat(50_000) + "\"}}\n{\"id\":8,\"method\n" + ping + "\n"));
        List<JsonObject> answers = out.toString(StandardCharsets.UTF_8).lines().map(line -> JsonParser.parseString(line).getAsJsonObject()).toList();
        assertEquals(List.of(7, 8, 9), answers.stream().map(answer -> answer.get("id").getAsInt()).toList());
        assertEquals("the request is longer than the 100 characters the project host reads", answers.get(0).get("error").getAsString());
        assertEquals("the request does not read", answers.get(1).get("error").getAsString());
        assertEquals("pong", answers.get(2).get("result").getAsString());
    }

    /** Elasticsearch on a machine without JDK 21: nothing of it can be read, and the window offers to download one. */
    @Test
    void anImportThatLacksGradlesJdkSaysWhichAsTheExampleSays(@TempDir Path root) throws IOException {
        Files.createDirectories(root.resolve("gradle"));
        Files.writeString(root.resolve("gradle/gradle-daemon-jvm.properties"), "toolchainVendor=adoptium\ntoolchainVersion=999\n");
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        Throwable failed = assertThrows(Problems.Problem.class,
                () -> ImportJvms.forGradle(root, new Protocol.ImportParams(root.toString(), 1, null, null, List.of(), null, List.of())));
        new Replies(out).error(7, Problems.say(failed), Problems.failure(new RuntimeException(failed)));
        assertEquals(JsonParser.parseString(Files.readString(EXAMPLES.resolve("error-missing-jdk.json"))),
                JsonParser.parseString(out.toString(StandardCharsets.UTF_8).replace("999", "21")));
    }

    /** The host says nothing of a module's platforms that the client would refuse: each is one thing wrong with the example's. */
    @Test
    void platformsThatDoNotAddUpAreNotSaid() throws IOException {
        Protocol.Platforms shared = platforms("partial-target-multiplatform.json"), app = platforms("partial-target-android.json");
        Protocol.Android sdk = app.android();
        List<Protocol.Target> twice = new ArrayList<>(shared.targets());
        twice.add(shared.targets().get(0));
        refused("a target has no name, or that of another", () -> new Protocol.Platforms(twice, shared.sourceSets(), shared.compilations(), null, List.of()));
        refused("for a target that is not there", () -> new Protocol.Platforms(List.of(), shared.sourceSets(), shared.compilations(), null, List.of()));
        refused("of a source set that is not there", () -> new Protocol.Platforms(shared.targets(), List.of(), shared.compilations(), null, List.of()));
        refused("refines one that is not there", () -> new Protocol.Platforms(shared.targets(),
                shared.sourceSets().stream().filter(set -> !set.key().equals("commonMain")).toList(), List.of(), null, List.of()));
        refused("of a variant that is not selected", () -> new Protocol.Platforms(app.targets(), app.sourceSets(), app.compilations(), null, List.of()));
        refused("which variant is selected", () -> android(sdk, "gone", "inferred", null, sdk.bootClasspath(), null));
        refused("which variant is selected", () -> android(sdk, null, null, null, sdk.bootClasspath(), null));
        refused("which variant is selected", () -> android(sdk, "freeDebug", "guessed", null, sdk.bootClasspath(), null));
        refused("neither what it is nor why", () -> android(sdk, "freeDebug", "inferred", null, List.of(), "no SDK"));
        refused("neither what it is nor why", () -> android(sdk, "freeDebug", "inferred", null, sdk.bootClasspath(), "no SDK"));
        Protocol.Android none = android(sdk, null, null, "no variant is called gone", null, "no SDK");
        refused("has source sets of a variant", () -> new Protocol.Platforms(app.targets(), app.sourceSets(), List.of(), none, List.of()));
        assertEquals(none, new Protocol.Platforms(List.of(), List.of(), List.of(), none, List.of()).android());
    }

    private static Protocol.Android android(Protocol.Android of, String selected, String by, String unselected, List<String> boot, String unknown) {
        return new Protocol.Android(of.pluginVersion(), of.variants(), selected, by, null, unselected, false, of.sdk(), boot, unknown, null);
    }

    private static Protocol.Platforms platforms(String file) throws IOException {
        JsonObject line = JsonParser.parseString(Files.readString(EXAMPLES.resolve(file))).getAsJsonObject();
        return Host.JSON.fromJson(line.get("partial"), Protocol.TargetEvaluated.class).target().platforms();
    }

    private static void refused(String said, Executable making) {
        String message = assertThrows(IllegalArgumentException.class, making).getMessage();
        assertTrue(message.contains(said), message);
    }

    private static <T> void roundTrip(String file, String kind, Class<T> type) throws IOException {
        JsonObject line = JsonParser.parseString(Files.readString(EXAMPLES.resolve(file))).getAsJsonObject();
        JsonElement value = line.get(kind);
        T read = Host.JSON.fromJson(value, type);
        assertEquals(value, Host.JSON.toJsonTree(read), file);
    }
}
