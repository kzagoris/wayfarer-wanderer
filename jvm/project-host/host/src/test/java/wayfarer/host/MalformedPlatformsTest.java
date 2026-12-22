package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import com.google.gson.JsonArray;
import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import java.io.IOException;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import org.junit.jupiter.api.Test;

/** What the app's own test refuses of the same file (JvmPlatformsTests.WhatTheHostRefusesTheAppDoes): neither end takes what the other would not. */
class MalformedPlatformsTest {
    @Test
    void whatTheAppRefusesTheHostDoes() throws IOException {
        JsonObject corpus = JsonParser.parseString(Files.readString(ProtocolExamplesTest.EXAMPLES.resolve("malformed-platforms.json"))).getAsJsonObject();
        List<String> wrong = new ArrayList<>();
        int refused = 0;
        for (JsonElement each : corpus.getAsJsonArray("cases")) {
            JsonObject one = each.getAsJsonObject();
            JsonElement target = corpus.getAsJsonObject("bases").get(one.get("base").getAsString()).deepCopy();
            for (Map.Entry<String, JsonElement> edit : one.getAsJsonObject("edits").entrySet()) {
                String[] steps = edit.getKey().substring(1).split("/");
                JsonElement at = target;
                for (int step = 0; step < steps.length - 1; step++) {
                    at = at instanceof JsonArray list ? list.get(Integer.parseInt(steps[step])) : at.getAsJsonObject().get(steps[step]);
                }
                at.getAsJsonObject().add(steps[steps.length - 1], edit.getValue());
            }
            boolean isRefused = one.get("refused").getAsBoolean();
            refused += isRefused ? 1 : 0;
            try {
                Host.JSON.fromJson(target, Protocol.BuildTarget.class);
                if (isRefused) {
                    wrong.add(one.get("name").getAsString() + " is taken");
                }
            } catch (RuntimeException failure) {
                if (!isRefused) {
                    wrong.add(one.get("name").getAsString() + " is refused: " + failure);
                }
            }
        }
        assertEquals(List.of(), wrong);
        assertTrue(refused >= 50, refused + " cases");
    }
}
