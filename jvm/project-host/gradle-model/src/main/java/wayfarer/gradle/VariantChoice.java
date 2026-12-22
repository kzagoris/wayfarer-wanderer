package wayfarer.gradle;

import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.function.Consumer;
import java.util.function.Predicate;
import java.util.regex.Pattern;

/**
 * Which variant of each Android module of a build is read. An application's is the one asked for, else the one the rule gives. Then what
 * these use: a library has the variant that Gradle resolved for the modules that use it. Where two of them have different ones, or
 * what one of them has cannot be told, it has none, and says why: nothing is taken in its place. Then the libraries that nothing uses, as an
 * application, and what they use; what only a variant that is not read uses is last. What an earlier of these rounds selected a later one leaves:
 * a guess of a library that nothing uses is not set against what an application is compiled with.
 */
final class VariantChoice {
    /** The most names a message lists. */
    private static final int LISTED = 20;
    private static final Pattern NAME = Pattern.compile("[A-Za-z][A-Za-z0-9_]{0,199}");

    /** An Android module, as the choice asks of it. */
    interface Module {
        String path();

        boolean application();

        Set<String> variants();

        /** Why its variants could not be read; null where they were. */
        String unread();

        /** The modules that any variant of it says it uses, itself or by its tests. Nothing is resolved for it. */
        Set<String> uses(boolean tests) throws Exception;

        /** The variant of each Android module that one of its own is compiled with, itself or its tests: null for one that is resolved and not known. */
        Map<String, String> resolved(String variant, boolean tests) throws Exception;
    }

    /** What is asked for: a name, {@code by} whom (request, gradleProperty, systemProperty or environment), or why that is none. */
    static final class Asked {
        final String name;
        final String by;
        final String problem;

        Asked(String name, String by, String problem) {
            this.name = name;
            this.by = by;
            this.problem = problem;
        }
    }

    /** A module's selection, whole. */
    static final class Chosen {
        String variant;
        String by;
        /** Who asked for what was selected, or for what could not be; null where nobody did. */
        String asked;
        String unselected;
        /** Whether that is for no variant having the name asked for, all of them being read. */
        boolean absent;
        final List<String> notes = new ArrayList<>();
    }

    private final Map<String, Module> modules = new LinkedHashMap<>();
    private final Map<String, Chosen> chosen = new LinkedHashMap<>();
    /** By the module used, the variant each user has of it (null for one not known), itself and by its tests. */
    private final Map<String, Map<String, String>> had = new LinkedHashMap<>(), hadByTests = new LinkedHashMap<>();
    private final Map<String, Set<String>> users = new LinkedHashMap<>(), testUsers = new LinkedHashMap<>();
    /** Why what a module is compiled with is not known, itself and by its tests. */
    private final Map<String, String> failed = new LinkedHashMap<>(), failedTests = new LinkedHashMap<>();

    private VariantChoice() {
    }

    /** Whether a word may be a variant's name. */
    static boolean isName(String word) {
        return NAME.matcher(word).matches();
    }

    /**
     * By each module's path. {@code strict} is whether a name that no module has is a problem: of a build that is included it is another's.
     * {@code failed} are the projects that could not be configured: they may use any library, so of one that no other uses nothing is guessed.
     */
    static Map<String, Chosen> of(Collection<? extends Module> all, Asked asked, boolean strict, Collection<String> failed) {
        VariantChoice choice = new VariantChoice();
        all.forEach(module -> choice.modules.put(module.path(), module));
        choice.choose(asked, strict, failed);
        return choice.chosen;
    }

    private void choose(Asked asked, boolean strict, Collection<String> broken) {
        List<Module> open = new ArrayList<>();
        for (Module module : modules.values()) {
            if (module.unread() != null || module.variants().isEmpty()) {
                none(module, module.unread() != null ? module.unread() : "it has no variant", null);
            } else {
                open.add(module);
            }
        }
        String name = asked == null ? null : asked.name;
        String wrong = asked == null ? null : asked.problem;
        boolean absent = false;
        if (name != null) {
            Set<String> names = new LinkedHashSet<>();
            // One that could not be read, or that is not here for it, may have it.
            boolean applications = !broken.isEmpty() || modules.values().stream().anyMatch(Module::application);
            boolean known = broken.isEmpty() && modules.values().stream().allMatch(module -> !module.application() || open.contains(module));
            open.stream().filter(module -> module.application() || !applications).forEach(module -> names.addAll(module.variants()));
            if (!names.contains(name)) {
                absent = strict && known;
                wrong = absent ? "no variant is called " + name + words(asked.by) + ": there are " + listed(names) : null;
                name = null;
            }
        }
        if (wrong != null) {
            for (Module module : open) {
                none(module, wrong, asked.by);
                chosen.get(module.path()).absent = absent;
            }
            return;
        }
        for (Module module : modules.values()) {
            uses(module, false, users);
            uses(module, true, testUsers);
        }
        String wanted = name;
        Consumer<Module> free = module -> {
            boolean has = wanted != null && module.variants().contains(wanted);
            select(module, has ? wanted : byRule(module.variants()), has ? "declared" : "inferred", has ? asked.by : null);
        };
        settle(open, module -> module.application(), free);
        Consumer<Module> alone = module -> {
            if (broken.isEmpty() || wanted != null && module.variants().contains(wanted)) {
                free.accept(module);
            } else {
                none(module, "whether what could not be configured is compiled with a variant of it is not known: " + listed(broken), null);
            }
        };
        settle(open, module -> !users.containsKey(module.path()) && !testUsers.containsKey(module.path()), alone);
        for (Module module : open) {
            if (isOpen(module.path())) {
                settle(open, one -> one == module, alone);
            }
        }
        if (wanted != null && chosen.values().stream().noneMatch(one -> wanted.equals(one.variant))) {
            open.stream().filter(module -> module.variants().contains(wanted)).forEach(module -> chosen.get(module.path()).notes
                    .add("the variant asked for, " + wanted + ", is not the one of it that the modules using it are compiled with"));
        }
    }

    /** Selects what is free to be, then what that uses, as far as it goes. */
    private void settle(List<Module> open, Predicate<Module> first, Consumer<Module> free) {
        for (Module module : open) {
            if (first.test(module) && isOpen(module.path())) {
                free.accept(module);
            }
        }
        for (boolean moved = true; moved;) {
            moved = false;
            // Those that modules use before those that only tests do; and one all of whose users are settled before one that is in a circle.
            for (int turn = 0; turn < 4 && !moved; turn++) {
                boolean tests = turn >= 2, circle = turn % 2 == 1;
                Map<String, Set<String>> using = tests ? testUsers : users;
                for (Module module : open) {
                    Set<String> by = using.get(module.path());
                    if (!isOpen(module.path()) || by == null || by.stream().noneMatch(one -> tells(one, module.path(), tests)) || !circle && by.stream().anyMatch(user -> waits(user))) {
                        continue;
                    }
                    follow(module, by, tests);
                    moved = true;
                    break;
                }
            }
        }
    }

    /** Whether a settled module has something to say of the variant of one it names. */
    private boolean tells(String user, String used, boolean tests) {
        return !isOpen(user) && (chosen.get(user).variant == null || (tests ? failedTests : failed).containsKey(user)
                || (tests ? hadByTests : had).getOrDefault(used, Collections.emptyMap()).containsKey(user));
    }

    /** Whether a module is to be settled by this round: one that something settled uses. */
    private boolean waits(String user) {
        if (!isOpen(user)) {
            return false;
        }
        Set<String> seen = new LinkedHashSet<>();
        List<String> next = new ArrayList<>();
        next.add(user);
        for (int at = 0; at < next.size(); at++) {
            for (String by : users.getOrDefault(next.get(at), Collections.emptySet())) {
                if (!isOpen(by)) {
                    return true;
                }
                if (seen.add(by)) {
                    next.add(by);
                }
            }
        }
        return false;
    }

    private void follow(Module module, Set<String> by, boolean tests) {
        Map<String, List<String>> variants = new LinkedHashMap<>();
        for (String user : by) {
            if (isOpen(user)) {
                continue;
            }
            String why = chosen.get(user).variant == null ? "of that none is selected" : (tests ? failedTests : failed).get(user);
            if (why != null) {
                none(module, "which variant of it " + user + " is compiled with is not known: " + why, null);
                return;
            }
        }
        for (Map.Entry<String, String> one : (tests ? hadByTests : had).get(module.path()).entrySet()) {
            if (one.getValue() == null || !module.variants().contains(one.getValue())) {
                none(module, "which variant of it " + one.getKey() + " is compiled with is not known: Gradle names one that the module does not tell", null);
                return;
            }
            variants.computeIfAbsent(one.getValue(), variant -> new ArrayList<>()).add(one.getKey());
        }
        if (variants.size() > 1) {
            List<String> each = new ArrayList<>();
            variants.forEach((variant, of) -> each.add(variant + " by " + listed(of)));
            none(module, "it is used in more than one variant: " + listed(each), null);
        } else {
            select(module, variants.keySet().iterator().next(), "effective", null);
        }
    }

    private boolean isOpen(String path) {
        return modules.containsKey(path) && !chosen.containsKey(path);
    }

    private void none(Module module, String why, String asked) {
        Chosen none = new Chosen();
        none.unselected = why;
        none.asked = asked;
        chosen.put(module.path(), none);
    }

    private void select(Module module, String variant, String by, String asked) {
        Chosen one = new Chosen();
        one.variant = variant;
        one.by = by;
        one.asked = asked;
        chosen.put(module.path(), one);
        for (boolean tests : new boolean[] {false, true}) {
            try {
                module.resolved(variant, tests).forEach((used, its) -> {
                    if (modules.containsKey(used) && !used.equals(module.path())) {
                        (tests ? hadByTests : had).computeIfAbsent(used, path -> new LinkedHashMap<>()).put(module.path(), its);
                        // One that is used by way of another module.
                        (tests ? testUsers : users).computeIfAbsent(used, path -> new LinkedHashSet<>()).add(module.path());
                    }
                });
                // Whatever of it could not be asked before, this names all it uses.
                (tests ? failedTests : failed).remove(module.path());
            } catch (Exception | LinkageError failure) {
                String why = KotlinCompiles.why(failure);
                (tests ? failedTests : failed).put(module.path(), "it could not be asked (" + why + ")");
                one.notes.add("which variants of other modules " + (tests ? "its tests are" : "it is") + " compiled with could not be asked (" + why + ")");
            }
        }
    }

    private void uses(Module module, boolean tests, Map<String, Set<String>> by) {
        try {
            for (String used : module.uses(tests)) {
                if (modules.containsKey(used) && !used.equals(module.path())) {
                    by.computeIfAbsent(used, path -> new LinkedHashSet<>()).add(module.path());
                }
            }
        } catch (Exception | LinkageError failure) {
            // What it resolves names them too, where it is settled.
            (tests ? failedTests : failed).putIfAbsent(module.path(), "what it uses could not be asked (" + KotlinCompiles.why(failure) + ")");
        }
    }

    /** The Kotlin server's own: the shortest name, of those one with "debug" in it, of those the first. */
    static String byRule(Set<String> names) {
        String best = null;
        for (String name : names) {
            if (best == null || name.length() < best.length() || name.length() == best.length() && isDebug(name) && !isDebug(best)) {
                best = name;
            }
        }
        return best;
    }

    private static boolean isDebug(String name) {
        return name.toLowerCase(Locale.ROOT).contains("debug");
    }

    private static String listed(Collection<String> names) {
        List<String> first = new ArrayList<>(names);
        return first.size() <= LISTED ? String.join(", ", first) : String.join(", ", first.subList(0, LISTED)) + " and " + (first.size() - LISTED) + " more";
    }

    /** What asks for a variant, but for Wayfarer's own request. */
    static String words(String by) {
        switch (by) {
            case "gradleProperty": return ", which the Gradle property lsp.android.variant asks for";
            case "systemProperty": return ", which the system property lsp.android.variant asks for";
            case "environment": return ", which LSP_ANDROID_VARIANT asks for";
            default: return "";
        }
    }
}
