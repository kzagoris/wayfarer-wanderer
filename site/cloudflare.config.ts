import { defineConfig } from "cf/config";

export default defineConfig({
  worker: {
    name: "wayfarer-wanderer-site",
    compatibilityDate: "2026-12-01",
    domains: ["wayfarer-wanderer-ide.net", "www.wayfarer-wanderer-ide.net"],
  },
});
