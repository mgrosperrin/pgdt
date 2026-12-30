import { readFileSync } from 'node:fs';
import { getInput, info, warning } from '@actions/core';
import { ActionError, github, text } from './host.ts';

const longest = 60_000;

interface Comment {
  id: number;
  body?: string;
  user?: { type?: string; login?: string };
}

/** Writes the report in the pull request. There is one comment for each input comment-id: the next report replaces it. */
export async function comment(markdown: string): Promise<void> {
  const event = JSON.parse(readFileSync(process.env.GITHUB_EVENT_PATH!, 'utf8')) as { pull_request?: { number: number } };
  if (event.pull_request === undefined) {
    info(text('comment.noPullRequest'));
    return;
  }

  const token = getInput('github-token');
  github.secret(token);
  const { GITHUB_API_URL: api, GITHUB_REPOSITORY: repository, GITHUB_SERVER_URL: server, GITHUB_RUN_ID: runId } = process.env;
  const marker = `<!-- pgdt-report ${getInput('comment-id').replaceAll(/[^\w.-]/g, '-')} -->`;
  const body = `${marker}\n${markdown.length <= longest ? markdown
    : `${markdown.slice(0, markdown.lastIndexOf('\n', longest))}\n\n${text('comment.cut', { url: `${server}/${repository}/actions/runs/${runId}` })}`}`;
  const send = (method: string, path: string, content?: object) => fetch(`${api}/${path}`, {
    method,
    headers: { Authorization: `Bearer ${token}`, Accept: 'application/vnd.github+json', 'User-Agent': 'pgdt', 'X-GitHub-Api-Version': '2022-11-28' },
    ...(content && { body: JSON.stringify(content) }),
  });
  const change = async (method: string, path: string, content?: object) => {
    const response = await send(method, `repos/${repository}/issues/${path}`, content);
    if (!response.ok) {
      throw new ActionError('comment.failed', { status: response.status });
    }

    return await response.json() as Comment[];
  };
  try {
    // The token of a person has a name. The one of a job does not, and writes as a bot.
    const user = await send('GET', 'user');
    const login = user.ok ? (await user.json() as { login?: string }).login : undefined;
    // Anyone can write the marker in a comment: only ours can be replaced.
    const isOurs = (item: Comment) => item.body?.startsWith(marker) && (login === undefined ? item.user?.type === 'Bot' : item.user?.login === login);
    const number = event.pull_request.number;
    for (let page = 1; ; page++) {
      const comments = await change('GET', `${number}/comments?per_page=100&page=${page}`);
      const previous = comments.find(isOurs);
      if (previous !== undefined) {
        await change('PATCH', `comments/${previous.id}`, { body });
        return;
      }

      if (comments.length < 100) {
        await change('POST', `${number}/comments`, { body });
        return;
      }
    }
  } catch (error) {
    // The report is in the summary: a missing comment is not a reason to stop.
    warning((error as Error).message);
  }
}
