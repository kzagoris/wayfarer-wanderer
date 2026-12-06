package wayfarer.preview;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;

import java.io.StringReader;
import org.junit.jupiter.api.Test;

/** The request queue's policies: the newest request alone, or every request of the newest batch. */
class RequestsTest {
    @Test
    void theNewestRequestReplacesAnyStillWaiting() throws InterruptedException {
        Requests<Wire.Request> requests = new Requests<>(Wire::request, new Requests.Latest<>());
        requests.read(new StringReader("{\"sequence\":1,\"xaml\":\"a\"}\n{\"sequence\":2,\"xaml\":\"b\"}\n"));
        assertEquals(2, requests.next().sequence());
        assertNull(requests.next());
    }

    @Test
    void aNewerBatchDropsWhatIsLeftOfAnOlderOne() throws InterruptedException {
        Requests<Wire.Request> requests = new Requests<>(Wire::request, new Requests.Batches<>(Wire.Request::sequence));
        requests.read(new StringReader(String.join("\n",
            "{\"sequence\":1,\"xaml\":\"a\"}", "{\"sequence\":1,\"xaml\":\"b\"}", "{\"sequence\":2,\"xaml\":\"c\"}",
            "{\"sequence\":1,\"xaml\":\"late\"}", "{\"sequence\":2,\"xaml\":\"d\"}", "")));
        assertEquals("c", requests.next().xaml());
        assertEquals("d", requests.next().xaml());
        assertNull(requests.next());
    }

    @Test
    void aLineThatIsNotARequestIsSkipped() throws InterruptedException {
        Requests<Wire.Request> requests = new Requests<>(Wire::request, new Requests.Latest<>());
        requests.read(new StringReader("not json\n{\"sequence\":3,\"xaml\":\"a\"}\n"));
        assertEquals(3, requests.next().sequence());
        assertNull(requests.next());
    }
}
