// The templates of src/PGDT.Templates, which the bundle puts in dist/templates.json. Nothing here uses VS Code.

export interface Parameter {
  name: string;
  description: string;
  default: string;
  choices?: string[];
}

interface Texts {
  name?: string;
  description?: string;
  parameters?: Record<string, string>;
}

export interface Template {
  id: string;
  name: string;
  description: string;
  kind: string;
  defaultName: string;
  parameters: Parameter[];
  files: Record<string, string>;
  translations: Record<string, Texts>;
}

export interface Catalog {
  sdkVersion: string;
  /** The words that cannot be a name without quotes. */
  reserved: string[];
  templates: Template[];
}

/** The template with its texts in a language, or in the same one without the region. What has no translation stays in English. */
export function translate(template: Template, language: string): Template {
  const texts = template.translations[language] ?? template.translations[language.split('-')[0]!];
  return texts === undefined ? template : {
    ...template,
    name: texts.name ?? template.name,
    description: texts.description ?? template.description,
    parameters: template.parameters.map(parameter => ({ ...parameter, description: texts.parameters?.[parameter.name] ?? parameter.description })),
  };
}

export const toIdentifier = (name: string, reserved: string[]): string =>
  /^[a-z_][a-z0-9_$]*$/.test(name) && !reserved.includes(name) ? name : `"${name.replaceAll('"', '""')}"`;

/** The files of a template, by relative path, for the values that the user gave. */
export function fill(catalog: Catalog, template: Template, values: Record<string, string>): Map<string, string> {
  const all: Record<string, string> = { sdkVersion: catalog.sdkVersion, ...values };
  const replace = (text: string, inPath: boolean) => text.replaceAll(/\{\{(\w+)(:identifier)?\}\}/g, (_, name: string, identifier?: string) => {
    const value = all[name] ?? '';
    // A name such as a/b is not a folder.
    return identifier ? toIdentifier(value, catalog.reserved) : inPath ? value.replaceAll(/[\\/:*?"<>|\p{Cc}]/gu, '_') : value;
  });
  return new Map(Object.entries(template.files).map(([path, text]) => [replace(path, true), replace(text, false)]));
}
