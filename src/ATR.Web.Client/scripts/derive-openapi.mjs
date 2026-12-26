// SPDX-License-Identifier: MIT
// Derives the OpenAPI document of each library of this workspace from ATR Web Eye's `openapi.json`, which stays the one
// document the backend's snapshot test writes, into `tmp/openapi/<library>.json` for ng-openapi-gen (`npm run api`).
//
//   node scripts/derive-openapi.mjs
//
// A library's document holds the operations of its tags and the schemas they reference, followed through each schema
// in turn. ng-openapi-gen 1.1 does not make this cut itself: with `includeTags` and `ignoreUnusedModels` it leaves out
// `ResponseError`, which appears only inside a nullable array and which `ResponseStatus` imports, and without
// `ignoreUnusedModels` it writes every schema into every library, the report types into the platform's.
//
// The script writes nothing and exits 1 when an operation's tags name no library or two, when a reference does not
// name a schema of the document, or when no library reaches a schema, so the libraries' clients hold every operation
// and every model of the document between them.
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

/** The tags of each library's operations. The platform library takes no tag of the reports. */
const LIBRARIES = {
  platform: ['Session'],
  reports: ['Overview', 'Reports'],
};

const METHODS = new Set(['get', 'put', 'post', 'delete', 'options', 'head', 'patch', 'trace']);
const SCHEMA = '#/components/schemas/';

const workspace = join(dirname(fileURLToPath(import.meta.url)), '..');
const source = JSON.parse(readFileSync(join(workspace, 'openapi.json'), 'utf8'));
const schemas = source.components?.schemas ?? {};

function fail(message) {
  console.error(`derive-openapi: ${message}`);
  process.exit(1);
}

/** Adds to `names` the name of every schema `value` references, directly or through the schemas it reaches. */
function collect(value, names) {
  if (Array.isArray(value)) {
    value.forEach((item) => collect(item, names));
  } else if (value !== null && typeof value === 'object') {
    for (const [key, item] of Object.entries(value)) {
      if (key !== '$ref') {
        collect(item, names);
        continue;
      }
      const name =
        typeof item === 'string' && item.startsWith(SCHEMA) ? item.slice(SCHEMA.length) : undefined;
      if (name === undefined || !Object.hasOwn(schemas, name)) {
        fail(`the reference ${JSON.stringify(item)} names no schema of openapi.json`);
      }
      if (!names.has(name)) {
        names.add(name);
        collect(schemas[name], names);
      }
    }
  }
  return names;
}

const libraryOf = new Map(
  Object.entries(LIBRARIES).flatMap(([library, tags]) => tags.map((tag) => [tag, library])),
);
const paths = Object.fromEntries(Object.keys(LIBRARIES).map((library) => [library, {}]));

for (const [path, item] of Object.entries(source.paths ?? {})) {
  for (const [method, operation] of Object.entries(item)) {
    if (!METHODS.has(method)) {
      continue;
    }
    const tags = operation.tags ?? [];
    const libraries = new Set(tags.map((tag) => libraryOf.get(tag)));
    if (libraries.size !== 1 || libraries.has(undefined)) {
      fail(
        `${method.toUpperCase()} ${path} has the tags ${JSON.stringify(tags)}, which name no library or two`,
      );
    }
    const [library] = libraries;
    // A path's own keys (parameters, summary) go with each library that takes one of its operations.
    paths[library][path] ??= Object.fromEntries(
      Object.entries(item).filter(([key]) => !METHODS.has(key)),
    );
    paths[library][path][method] = operation;
  }
}

const documents = Object.entries(paths).map(([library, libraryPaths]) => {
  const names = collect(libraryPaths, new Set());
  const document = {
    ...source,
    paths: libraryPaths,
    components: {
      ...source.components,
      schemas: Object.fromEntries(Object.entries(schemas).filter(([name]) => names.has(name))),
    },
    tags: (source.tags ?? []).filter((tag) => LIBRARIES[library].includes(tag.name)),
  };
  return { library, document, names };
});

const unreached = Object.keys(schemas).filter(
  (name) => !documents.some(({ names }) => names.has(name)),
);
if (unreached.length > 0) {
  fail(`no library's operations reach the schemas ${unreached.join(', ')}`);
}

const directory = join(workspace, 'tmp', 'openapi');
mkdirSync(directory, { recursive: true });
for (const { library, document, names } of documents) {
  writeFileSync(join(directory, `${library}.json`), JSON.stringify(document, null, 2) + '\n');
  const operations = Object.values(document.paths).flatMap((item) =>
    Object.keys(item).filter((key) => METHODS.has(key)),
  );
  console.log(`derive-openapi: ${library}: ${operations.length} operations, ${names.size} schemas`);
}
