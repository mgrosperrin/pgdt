import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import * as vscode from 'vscode';
import type { Message } from './cli.ts';
import { Cancelled, errorsOf, Failure, nameOf, type Pgdt, type Side, withProgress } from './pgdt.ts';

interface Step extends Message {
  number: number;
  element?: string;
  sql?: string;
  nonTransactional?: boolean;
  dataLoss?: Message;
}

export interface Report {
  summary: { steps: number; create: number; alter: number; rename: number; drop: number; dataLoss: number; nonTransactional: number; exclusiveLock: number };
  steps: Step[];
  checks: (Message & { passed: boolean })[];
}

interface Published {
  outcome: 'published' | 'tried' | 'nothingToDo' | 'blocked' | 'failed';
  steps?: number;
  lastStep?: number;
}

/** What to deploy, and how. */
export interface Plan {
  source: Side;
  target: Side;
  /** Options, a profile and variables, as arguments. */
  args: string[];
  /** The ids of the chosen Differences, or nothing for all. */
  include?: string[];
  /** What to say before the question, such as a profile that is for another database. */
  warning?: string;
}

/** Reports, scripts and deployments, with pgdt. */
export class Deployment {
  constructor(private readonly pgdt: Pgdt) {}

  /** Opens the script in an editor. Nothing is written on the disk. */
  async script(plan: Plan, parent?: AbortSignal): Promise<void> {
    const { script, steps } = await this.prepare(plan, (args, passwords) => withProgress(vscode.l10n.t('Writing the script'), async signal =>
      this.pgdt.check(await this.pgdt.run<{ script: string; steps: number }>(['script', ...args], passwords, signal)), parent));
    if (steps === 0) {
      void vscode.window.showInformationMessage(vscode.l10n.t('There is nothing to deploy.'));
      return;
    }

    await vscode.window.showTextDocument(await vscode.workspace.openTextDocument({ language: 'pgdt-sql', content: script }));
  }

  /** Says what would change, and does it when the user agrees. */
  async publish(plan: Plan, parent?: AbortSignal): Promise<boolean> {
    return await this.prepare(plan, async (args, passwords, folder) => {
      const read = () => withProgress(vscode.l10n.t('Comparing with {0}', nameOf(plan.target)), async signal => this.pgdt.check(await this.pgdt.run<Report>(['report', ...args], passwords, signal)), parent);
      let report = await read();
      if (report.summary.steps === 0) {
        void vscode.window.showInformationMessage(vscode.l10n.t('{0} already has this structure.', nameOf(plan.target)));
        return false;
      }

      // The question can wait for hours. The answer is only about what it said.
      let mode: 'publish' | 'try' | undefined;
      for (let isSame = false, warning = plan.warning; !isSame;) {
        mode = await this.confirm({ ...plan, warning }, report, () => this.showReport(args, passwords, folder));
        if (mode === undefined) {
          return false;
        }

        const now = await read();
        isSame = contentOf(now) === contentOf(report);
        report = now;
        warning = vscode.l10n.t('What to do has changed since the last question.');
      }

      const loses = report.summary.dataLoss > 0 ? ['--block-on-possible-data-loss=false'] : [];
      const { code, result } = await withProgress(vscode.l10n.t('Deploying to {0}', nameOf(plan.target)), (signal, say) =>
        this.pgdt.run<Published>(['publish', ...args, ...(mode === 'try' ? ['--dry-run'] : loses)], passwords, signal, say), parent).then(run => run, (error: unknown) => {
        if (mode === 'publish' && error instanceof Cancelled && error.hasStarted) {
          return { code: -1, result: undefined };
        }

        throw error;
      });
      if (code === -1) {
        void vscode.window.showWarningMessage(vscode.l10n.t('The deployment to {0} was cancelled. The steps that it had committed stay: compare again to see them.', nameOf(plan.target)));
        return true;
      }

      if (result?.outcome === 'failed' && result.lastStep) {
        const step = report.steps.find(({ number }) => number === result.lastStep);
        throw new Failure([vscode.l10n.t('The deployment stopped at the step {0}: {1}', result.lastStep, step?.message ?? ''), ...errorsOf(result)].join('\n'));
      }

      const { outcome, steps } = this.pgdt.check({ code, result });
      void vscode.window.showInformationMessage(outcome === 'tried' ? vscode.l10n.t('The deployment works. Everything was cancelled.')
        : outcome === 'nothingToDo' ? vscode.l10n.t('{0} already has this structure.', nameOf(plan.target))
        : vscode.l10n.t('{0} now has this structure. Steps: {1}', nameOf(plan.target), steps ?? 0));
      return outcome === 'published';
    });
  }

  /** Asks until the user chooses: reading the report comes back to the question. */
  private async confirm(plan: Plan, { summary, steps, checks }: Report, showReport: () => Promise<void>): Promise<'publish' | 'try' | undefined> {
    const losses = steps.filter(({ dataLoss }) => dataLoss !== undefined);
    const detail = [
      ...(plan.warning === undefined ? [] : [`⚠ ${plan.warning}`]),
      vscode.l10n.t('Steps: {0}. To create: {1}. To change: {2}. To rename: {3}. To drop: {4}.', summary.steps, summary.create, summary.alter, summary.rename, summary.drop),
      ...(summary.nonTransactional > 0 ? [vscode.l10n.t('Steps that stay when a later one fails: {0}.', summary.nonTransactional)] : []),
      ...checks.filter(({ passed }) => !passed).map(({ message }) => `✗ ${message}`),
      ...(losses.length > 0 ? [vscode.l10n.t('This destroys data:'), ...losses.slice(0, 8).map(({ dataLoss }) => `• ${dataLoss!.message}`), ...(losses.length > 8 ? ['…'] : [])] : []),
    ].join('\n');
    const publish = losses.length > 0 ? vscode.l10n.t('Publish and Destroy Data') : vscode.l10n.t('Publish');
    const attempt = vscode.l10n.t('Try, Then Cancel');
    const read = vscode.l10n.t('Read the Report');
    const choice = await vscode.window.showWarningMessage(vscode.l10n.t('Publish {0} to {1}?', nameOf(plan.source), nameOf(plan.target)), { modal: true, detail }, publish, attempt, read);
    if (choice === read) {
      await showReport();
      const next = await vscode.window.showInformationMessage(vscode.l10n.t('Publish {0} to {1}?', nameOf(plan.source), nameOf(plan.target)), publish, attempt);
      return next === publish ? 'publish' : next === attempt ? 'try' : undefined;
    }

    return choice === publish ? 'publish' : choice === attempt ? 'try' : undefined;
  }

  private async showReport(args: string[], passwords: string[], folder: string): Promise<void> {
    const file = join(folder, 'report.md');
    const { code } = await this.pgdt.run(['report', ...args, '--output-file', file], passwords, undefined, undefined, 'markdown');
    if (code === 0) {
      const text = new TextDecoder().decode(await vscode.workspace.fs.readFile(vscode.Uri.file(file)));
      await vscode.window.showTextDocument(await vscode.workspace.openTextDocument({ language: 'markdown', content: text }), { preview: true });
    }
  }

  /** The arguments of a plan. Ids go in a file: thousands of them are too long for a command. */
  private async prepare<T>({ source, target, args, include }: Plan, action: (args: string[], passwords: string[], folder: string) => PromiseLike<T>): Promise<T> {
    const sides = await this.pgdt.sides({ source, target });
    const folder = mkdtempSync(join(tmpdir(), 'pgdt-'));
    try {
      const selection = join(folder, 'selection.json');
      if (include !== undefined) {
        writeFileSync(selection, JSON.stringify({ schemaVersion: 1, include }));
      }

      return await action([...sides.args, ...args, ...(include === undefined ? [] : ['--selection-file', selection])], sides.passwords, folder);
    } finally {
      rmSync(folder, { recursive: true, force: true });
    }
  }
}

/** What a user agrees with. */
const contentOf = ({ steps, checks }: Report): string => JSON.stringify([steps.map(({ sql, message, dataLoss }) => [sql, message, dataLoss?.message]), checks.map(({ message, passed }) => [message, passed])]);
