import { readdirSync, readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

const FOLDER = fileURLToPath(new URL("../examples/", import.meta.url));

/** Code for unity_code by topic. The first line of each file says what it does. test/editor.test.mjs runs them all. */
export const examples = new Map(
  readdirSync(FOLDER)
    .filter((file) => file.endsWith(".cs"))
    .sort()
    .map((file) => {
      const code = readFileSync(FOLDER + file, "utf8").replaceAll("\r\n", "\n");
      return [file.slice(0, -3), { code, summary: code.slice(3, code.indexOf("\n")) }] as const;
    }),
);
