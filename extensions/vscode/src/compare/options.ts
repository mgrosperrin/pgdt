import * as vscode from 'vscode';

/** An option of pgdt that the comparison shows. The name is the one of a publish profile. */
export interface Option {
  name: string;
  /** Whether it changes the list of Differences, or only their deployment. */
  scope: 'compare' | 'deploy';
  type: 'boolean' | 'text' | 'number' | 'choice';
  /** Whether pgdt does it when nobody chose. */
  isOn: boolean;
  label: string;
  choices?: { value: string; label: string }[];
}

const names: [string, Option['scope'], Option['type']][] = [
  ['includeSchemas', 'compare', 'text'], ['excludeSchemas', 'compare', 'text'], ['excludeObjects', 'compare', 'text'], ['excludeObjectTypes', 'compare', 'text'],
  ['ignoreOwner', 'compare', 'boolean'], ['ignorePrivileges', 'compare', 'boolean'], ['ignoreComments', 'compare', 'boolean'], ['dropPrivilegesNotInSource', 'compare', 'boolean'],
  ['transactionMode', 'deploy', 'choice'], ['onUnverifiable', 'deploy', 'choice'], ['lockTimeout', 'deploy', 'number'], ['statementTimeout', 'deploy', 'number'], ['commandTimeout', 'deploy', 'number'],
  ['createIndexesConcurrently', 'deploy', 'boolean'], ['populateMaterializedViews', 'deploy', 'boolean'], ['replaceEnums', 'deploy', 'boolean'],
];

export const optionNames = names.map(([name]) => name);

export function describeOptions(): Option[] {
  const labels: Record<string, string> = {
    includeSchemas: vscode.l10n.t('Only these schemas (a,b)'),
    excludeSchemas: vscode.l10n.t('Without these schemas (a,b)'),
    excludeObjects: vscode.l10n.t('Without these objects (app.tmp_*)'),
    excludeObjectTypes: vscode.l10n.t('Without these types of objects (extension)'),
    ignoreOwner: vscode.l10n.t('Ignore owners'),
    ignorePrivileges: vscode.l10n.t('Ignore privileges'),
    ignoreComments: vscode.l10n.t('Ignore comments'),
    dropPrivilegesNotInSource: vscode.l10n.t('Take back the privileges that the source does not have'),
    transactionMode: vscode.l10n.t('Transactions'),
    onUnverifiable: vscode.l10n.t('When PGDT cannot compare two values'),
    lockTimeout: vscode.l10n.t('Seconds to wait for a lock'),
    statementTimeout: vscode.l10n.t('Seconds that a statement can run'),
    commandTimeout: vscode.l10n.t('Seconds to wait for a statement'),
    createIndexesConcurrently: vscode.l10n.t('Create indexes without stopping those who write'),
    populateMaterializedViews: vscode.l10n.t('Fill the new materialized views'),
    replaceEnums: vscode.l10n.t('Replace enumerations when values go or move'),
  };
  const choices: Record<string, Option['choices']> = {
    transactionMode: [
      { value: '', label: vscode.l10n.t('As usual') },
      { value: 'single', label: vscode.l10n.t('One for everything') },
      { value: 'perBatch', label: vscode.l10n.t('One for each step') },
      { value: 'none', label: vscode.l10n.t('None') },
    ],
    onUnverifiable: [
      { value: '', label: vscode.l10n.t('As usual') },
      { value: 'warn', label: vscode.l10n.t('Warn') },
      { value: 'ignore', label: vscode.l10n.t('Ignore') },
      { value: 'fail', label: vscode.l10n.t('Stop') },
    ],
  };
  return names.map(([name, scope, type]) => ({ name, scope, type, isOn: name === 'populateMaterializedViews', label: labels[name]!, choices: choices[name] }));
}

/** The kinds of elements, for people. One that a newer pgdt has keeps its id. */
export const describeKinds = (): Record<string, string> => ({
  schema: vscode.l10n.t('Schemas'),
  extension: vscode.l10n.t('Extensions'),
  table: vscode.l10n.t('Tables'),
  view: vscode.l10n.t('Views'),
  'materialized-view': vscode.l10n.t('Materialized views'),
  index: vscode.l10n.t('Indexes'),
  sequence: vscode.l10n.t('Sequences'),
  function: vscode.l10n.t('Functions'),
  procedure: vscode.l10n.t('Procedures'),
  aggregate: vscode.l10n.t('Aggregates'),
  trigger: vscode.l10n.t('Triggers'),
  'event-trigger': vscode.l10n.t('Event triggers'),
  policy: vscode.l10n.t('Policies'),
  enum: vscode.l10n.t('Enumerations'),
  domain: vscode.l10n.t('Domains'),
  'composite-type': vscode.l10n.t('Composite types'),
  'range-type': vscode.l10n.t('Range types'),
  collation: vscode.l10n.t('Collations'),
  statistics: vscode.l10n.t('Statistics'),
  'default-privileges': vscode.l10n.t('Default privileges'),
});
