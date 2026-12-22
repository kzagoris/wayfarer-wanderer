package wayfarer.gradle;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.TreeSet;
import org.gradle.api.Project;
import org.gradle.api.artifacts.Configuration;
import org.gradle.api.artifacts.result.ResolvedArtifactResult;
import org.gradle.api.artifacts.result.ResolvedComponentResult;
import org.gradle.api.artifacts.result.ResolvedVariantResult;
import org.gradle.api.attributes.Attribute;
import org.gradle.api.attributes.AttributeContainer;
import org.gradle.api.capabilities.Capability;

/** Which of what a project gives something resolved is: by the attributes and capabilities both have, never by what either is called. */
final class ResolvedVariants {
    /** What says in which form a thing is given, which one variant has several of. */
    private static final Set<String> FORM = new HashSet<>(Arrays.asList("artifactType", "org.gradle.libraryelements"));

    private ResolvedVariants() {
    }

    /** The variants of a component that an artifact of it may be of: one with the same capabilities (a module and its test fixtures differ in them) and, of several such, the same attributes. */
    static List<ResolvedVariantResult> of(ResolvedComponentResult component, ResolvedArtifactResult artifact) {
        List<ResolvedVariantResult> provide = new ArrayList<>(), alike = new ArrayList<>();
        Set<String> provided = capabilities(artifact.getVariant().getCapabilities());
        Map<String, String> attributes = attributes(artifact.getVariant().getAttributes());
        for (ResolvedVariantResult variant : component.getVariants()) {
            if (capabilities(variant.getCapabilities()).equals(provided)) {
                provide.add(variant);
                if (attributes(variant.getAttributes()).equals(attributes)) {
                    alike.add(variant);
                }
            }
        }
        return provide.size() > 1 ? alike : provide;
    }

    /** Whether what was resolved is what a project gives by one of its configurations. */
    static boolean isOf(ResolvedVariantResult resolved, Project project, Configuration given) {
        Set<String> own = capabilities(given.getOutgoing().getCapabilities());
        if (own.isEmpty()) {
            own.add(project.getGroup() + ":" + project.getName());
        }
        return capabilities(resolved.getCapabilities()).equals(own) && attributes(resolved.getAttributes()).equals(attributes(given.getAttributes()));
    }

    private static Set<String> capabilities(Iterable<? extends Capability> capabilities) {
        Set<String> names = new TreeSet<>();
        for (Capability one : capabilities) {
            names.add(one.getGroup() + ":" + one.getName());
        }
        return names;
    }

    /** By name and word: what Gradle resolved may have them as words alone. */
    private static Map<String, String> attributes(AttributeContainer attributes) {
        Map<String, String> words = new TreeMap<>();
        for (Attribute<?> attribute : attributes.keySet()) {
            if (!FORM.contains(attribute.getName())) {
                words.put(attribute.getName(), String.valueOf(attributes.getAttribute(attribute)));
            }
        }
        return words;
    }
}
