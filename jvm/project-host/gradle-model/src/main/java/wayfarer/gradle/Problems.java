package wayfarer.gradle;

import java.util.AbstractList;
import java.util.ArrayList;
import java.util.List;

/** What is wrong with a part of the model, each once: no more of them, and none longer, than a person would read. */
final class Problems extends AbstractList<String> {
    private static final int MOST = 100;
    private final List<String> said = new ArrayList<>();
    private int more;

    @Override
    public boolean add(String problem) {
        String message = Redaction.message(problem);
        if (said.contains(message)) {
            return false;
        }
        if (said.size() == MOST) {
            more++;
            return false;
        }
        return said.add(message);
    }

    @Override
    public String get(int at) {
        return at < said.size() || more == 0 ? said.get(at) : "and " + more + " more";
    }

    @Override
    public int size() {
        return said.size() + (more > 0 ? 1 : 0);
    }
}
