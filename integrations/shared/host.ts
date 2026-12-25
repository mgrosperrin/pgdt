import type messages from './messages.json';
import type { Connection } from './connection.ts';

export type Values = Record<string, string | number>;
export type MessageKey = keyof typeof messages;

/** What GitHub and Azure do in their own way. The names of inputs are those of GitHub, such as allow-data-loss. */
export interface Host {
  /** An input, or an empty text. */
  input(name: string): string;
  /** The name of an input, as people write it. */
  nameOf(input: string): string;
  text(key: MessageKey, values?: Values): string;
  /** Hides a value in the log. */
  secret(value: string): void;
  info(message: string): void;
  /** Shows lines of a program, which cannot give orders to the agent. */
  open(): { line(text: string): void; close(): void };
  output(name: string, value: string): void;
  /** Adds Markdown to the summary of the run. */
  summary(markdown: string): Promise<void>;
  /** Keeps a file with the run. */
  upload(artifact: string, file: string): Promise<void>;
  connect(): Promise<Connection>;
  /** A folder that is deleted after the job. */
  readonly temporary: string;
  /** Shows the problems that MSBuild writes at their place. */
  showProblems(): void;
  readonly tools: {
    addPath(folder: string): void;
    find(version: string): string;
    /** @returns The file, or null when it is not there. */
    download(url: string): Promise<string | null>;
    install(archive: string, version: string): Promise<string>;
  };
}

/** Something to say to the person who wrote the pipeline. */
export class Problem extends Error {
  constructor(readonly key: MessageKey, readonly values: Values = {}) {
    super(key);
  }
}

/** Puts values in the words of a message. */
export const format = (text: string, values: Values): string => text.replace(/\{(\w+)\}/g, (_, name: string) => String(values[name]));
