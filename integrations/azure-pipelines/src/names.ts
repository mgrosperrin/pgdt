import type shared from '../../shared/messages.json';
import type own from './messages.json';

export type Key = keyof typeof shared | keyof typeof own;

/** The names of the values in a text, in their order. */
export const order = (text: string): string[] => [...text.matchAll(/\{(\w+)\}/g)].map(match => match[1]!);

/** The name of an input or of a message for Azure: allowDataLoss for allow-data-loss, and toolFound for tool.found. */
export const toCamel = (name: string): string => name.replaceAll(/[-.](\w)/g, (_, letter: string) => letter.toUpperCase());
