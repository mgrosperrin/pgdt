// Tries PGDT on the databases of real applications. docs/agents/testing.md explains it.
//   node eng/corpus.mjs schemas [<name>...]    makes artifacts/corpus/<name>.sql: starts each application on an empty database, then dumps it
//   node eng/corpus.mjs check [--postgres 15,16,17,18,19] [<name>...]    imports, builds, compares, publishes and repairs each one
//   node eng/corpus.mjs cultures [<name>...]    does the same work as someone in the United States, in France and in Turkey
//   node eng/corpus.mjs table    writes docs/user/compatibility.md from the results in artifacts/corpus
// It needs Docker, and eng/build.sh local-feed before "check".
import { execFile } from 'node:child_process';
import { createReadStream, existsSync, mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const folder = join(root, 'artifacts', 'corpus');
const corpus = JSON.parse(readFileSync(join(root, 'tests', 'corpus', 'corpus.json'), 'utf8'));
const user = 'corpus';
const password = 'corpus';
const sleep = seconds => new Promise(done => setTimeout(done, 1000 * seconds));

const [command, ...rest] = process.argv.slice(2);
let versions = [15, 16, 17, 18, 19];
const names = [];
for (let i = 0; i < rest.length; i++) {
  if (rest[i] === '--postgres') versions = rest[++i].split(',').map(Number);
  else if (rest[i] in corpus) names.push(rest[i]);
  else throw new Error(`Unknown: ${rest[i]}`);
}
if (names.length === 0) names.push(...Object.keys(corpus));

/** Runs a program, and gives its exit code and what it wrote. */
const run = (program, args, { input, env, cwd } = {}) => new Promise(done => {
  let memory = 0;
  const child = execFile(program, args, { maxBuffer: 1 << 29, env: { ...process.env, ...env }, cwd }, (error, stdout, stderr) =>
    done({ code: error === null ? 0 : typeof error.code === 'number' ? error.code : -1, stdout, stderr, memory }));
  // The most memory that Linux saw in one process: a build starts the compiler in another one. What ends quickly has used little.
  const lookAt = pid => {
    try {
      memory = Math.max(memory, Number(/VmHWM:\s+(\d+)/.exec(readFileSync(`/proc/${pid}/status`, 'utf8'))?.[1] ?? 0) / 1024);
      for (const thread of readdirSync(`/proc/${pid}/task`)) readFileSync(`/proc/${pid}/task/${thread}/children`, 'utf8').split(' ').filter(Boolean).forEach(lookAt);
    } catch { }
  };
  const look = setInterval(() => lookAt(child.pid), 100);
  child.on('exit', () => clearInterval(look));
  child.stdin.on('error', () => {});
  if (input !== undefined) createReadStream(input).pipe(child.stdin); else child.stdin.end();
});
const docker = async (...args) => {
  const result = await run('docker', args);
  if (result.code !== 0) throw new Error(`docker ${args[0]}: ${result.stderr.trim().split('\n').at(-1)}`);
  return result.stdout.trim();
};

/** A server of PostgreSQL that lives as long as the action. */
async function withPostgres(version, action) {
  const name = `pgdt-corpus-${version}-${process.pid}`;
  await docker('network', 'create', name);
  try {
    await docker('run', '--detach', '--name', name, '--network', name, '--publish', '127.0.0.1::5432', '--shm-size', '1g',
      '--env', `POSTGRES_USER=${user}`, '--env', `POSTGRES_PASSWORD=${password}`, `postgres:${version}`,
      '-c', 'fsync=off', '-c', 'max_locks_per_transaction=2048');
    const psql = async (database, sql) => docker('exec', name, 'psql', '-XAtqU', user, '-v', 'ON_ERROR_STOP=1', '-h', '127.0.0.1', '-d', database, '-c', sql);
    for (let tries = 0; ; tries++) {
      try { await psql('postgres', 'SELECT 1'); break; } catch (error) { if (tries === 60) throw error; await sleep(1); }
    }
    const port = (await docker('port', name, '5432/tcp')).split('\n')[0].split(':').at(-1);
    return await action({ name, psql, connection: database => `Host=127.0.0.1;Port=${port};Username=${user};Password=${password};Database=${database}` });
  } finally {
    await run('docker', ['rm', '--force', '--volumes', name]);
    await run('docker', ['network', 'rm', name]);
  }
}

const ours = "n.nspname !~ '^(pg_|information_schema$)'";

/** Starts an application on an empty database until its tables do not change any more. */
async function makeSchema(name, server) {
  const { sql, image, env, command: args = [] } = corpus[name];
  const file = join(folder, `${name}.sql`);
  if (sql !== undefined) {
    const answer = await fetch(sql);
    if (!answer.ok) throw new Error(`${sql}: ${answer.status}`);
    writeFileSync(file, await answer.text());
    return;
  }

  const fill = text => text.replace(/\{(\w+)\}/g, (all, key) => ({ host: server.name, user, password, database: name })[key] ?? all);
  await server.psql('postgres', `CREATE DATABASE ${name}`);
  await docker('pull', '--quiet', image);
  const container = `${server.name}-${name}`;
  await docker('run', '--detach', '--name', container, '--network', server.name, ...Object.entries(env).flatMap(([key, value]) => ['--env', `${key}=${fill(value)}`]), image, ...args.map(fill));
  try {
    for (let last = '', same = 0, tries = 0; same < 6; tries++) {
      if (tries === 90) throw new Error('its tables still change after 8 minutes');
      await sleep(5);
      const now = await server.psql(name, `SELECT count(*), sum(relnatts), max(c.oid) FROM pg_class c JOIN pg_namespace n ON n.oid = relnamespace WHERE ${ours}`);
      const isRunning = await docker('inspect', '--format', '{{.State.Running}}', container) === 'true';
      same = now === last && !now.startsWith('0|') ? same + 1 : 0;
      last = now;
      if (!isRunning) {
        const code = await docker('inspect', '--format', '{{.State.ExitCode}}', container);
        if (code !== '0') throw new Error(`it stopped with the code ${code}`);
        break;
      }
    }
    const dump = await docker('exec', server.name, 'pg_dump', '-U', user, '--schema-only', '--no-owner', '--no-privileges', name);
    if (!dump.includes('CREATE TABLE')) throw new Error(`it made no table. ${(await run('docker', ['logs', '--tail', '5', container])).stderr}`);
    writeFileSync(file, `${dump}\n`);
  } finally {
    await run('docker', ['rm', '--force', '--volumes', container]);
    // The disk of a CI machine cannot have all these images.
    if (process.env.CI === 'true') await run('docker', ['rmi', image]);
  }
}

/** What someone could do to a database by hand: a deployment must repair all of it. */
const damage = `
DO $$
DECLARE one record;
BEGIN
  FOR one IN SELECT format('DROP INDEX %s', x.indexrelid::regclass) AS sql FROM pg_index x JOIN pg_class c ON c.oid = x.indexrelid JOIN pg_namespace n ON n.oid = c.relnamespace
      WHERE ${ours} AND NOT c.relispartition AND NOT EXISTS (SELECT FROM pg_depend d WHERE d.objid = c.oid AND d.deptype IN ('i', 'P', 'S')) AND NOT EXISTS (SELECT FROM pg_depend d WHERE d.refobjid = c.oid)
      AND NOT EXISTS (SELECT FROM pg_depend d WHERE d.objid = c.oid AND d.deptype = 'e') AND hashtext(c.relname) % 7 = 0 LOOP EXECUTE one.sql; END LOOP;
  FOR one IN SELECT format('ALTER TABLE %s ALTER COLUMN %I DROP DEFAULT', a.attrelid::regclass, a.attname) AS sql FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
      WHERE ${ours} AND c.relkind IN ('r', 'p') AND a.atthasdef AND a.attgenerated = '' AND a.attinhcount = 0 AND hashtext(a.attname || c.relname) % 9 = 0 LOOP EXECUTE one.sql; END LOOP;
  FOR one IN SELECT format('ALTER TABLE %s ADD COLUMN pgdt_extra integer', c.oid::regclass) AS sql FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
      WHERE ${ours} AND c.relkind = 'r' AND NOT c.relispartition AND c.reloftype = 0 AND hashtext(c.relname) % 5 = 1 LOOP EXECUTE one.sql; END LOOP;
  FOR one IN SELECT format('ALTER TABLE %s DROP CONSTRAINT %I CASCADE', r.conrelid::regclass, r.conname) AS sql FROM pg_constraint r JOIN pg_class c ON c.oid = r.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace
      WHERE ${ours} AND r.contype IN ('c', 'f') AND r.coninhcount = 0 AND r.conislocal AND r.conparentid = 0 AND hashtext(r.conname) % 6 = 2 LOOP EXECUTE one.sql; END LOOP;
  FOR one IN SELECT format('ALTER TABLE %s ALTER COLUMN %I TYPE text', a.attrelid::regclass, a.attname) AS sql FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
      WHERE ${ours} AND c.relkind = 'r' AND NOT c.relispartition AND a.attinhcount = 0 AND a.atttypid = 'varchar'::regtype AND NOT EXISTS (SELECT FROM pg_depend d WHERE d.refobjid = c.oid AND d.refobjsubid = a.attnum) AND hashtext(a.attname || c.relname) % 9 = 1 LOOP EXECUTE one.sql; END LOOP;
  FOR one IN SELECT format('ALTER TABLE %s DROP COLUMN %I CASCADE', a.attrelid::regclass, a.attname) AS sql FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
      WHERE ${ours} AND c.relkind = 'r' AND NOT c.relispartition AND c.reloftype = 0 AND a.attnum > 0 AND NOT a.attisdropped AND a.attinhcount = 0 AND hashtext(a.attname || c.relname) % 23 = 2
      AND NOT EXISTS (SELECT FROM pg_inherits i WHERE i.inhparent = c.oid) LOOP EXECUTE one.sql; END LOOP;
  FOR one IN SELECT format('DROP ROUTINE IF EXISTS %s CASCADE', p.oid::regprocedure) AS sql FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
      WHERE ${ours} AND p.prokind = 'f' AND NOT EXISTS (SELECT FROM pg_depend d WHERE d.objid = p.oid AND d.deptype = 'e') AND hashtext(p.proname) % 5 = 1 LOOP EXECUTE one.sql; END LOOP;
  FOR one IN SELECT format('DROP TABLE IF EXISTS %s CASCADE', c.oid::regclass) AS sql FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
      WHERE ${ours} AND c.relkind = 'r' AND NOT c.relispartition AND NOT EXISTS (SELECT FROM pg_depend d WHERE d.objid = c.oid AND d.deptype = 'e') AND hashtext(c.relname) % 11 = 3 LOOP EXECUTE one.sql; END LOOP;
END $$;`;

const pgdt = (...args) => run('dotnet', [join(root, 'artifacts', 'bin', 'PGDT.Cli', 'release', 'PGDT.Cli.dll'), ...args]);

/** What nobody should wait for or pay, whatever the database, on a small machine of CI. */
const maximumSeconds = 60;
const maximumMegabytes = 1500;

/** Everything that PGDT does with a database, and what is not right after it. */
async function checkOne(name, version, server) {
  const work = join(folder, `${name}-${version}`);
  rmSync(work, { recursive: true, force: true });
  mkdirSync(work, { recursive: true });
  const [source, copy, second] = [name, `${name}_copy`, `${name}_second`];
  await server.psql('postgres', `CREATE DATABASE ${source}`);
  await server.psql('postgres', `CREATE DATABASE ${copy}`);
  await server.psql('postgres', `CREATE DATABASE ${second}`);
  const load = await run('docker', ['exec', '-i', server.name, 'psql', '-XqU', user, '-d', source], { input: join(folder, `${name}.sql`) });
  // A version does not know some settings of another one.
  const refused = load.stderr.split('\n').filter(line => line.includes('ERROR:') && !line.includes('configuration parameter'));
  const count = async (database, kinds) => Number(await server.psql(database, `SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE ${ours} AND c.relkind IN (${kinds})`));
  const result = {
    name, version, refused: refused.length, problems: [], seconds: {}, megabytes: 0,
    tables: await count(source, "'r','p'"), indexes: await count(source, "'i','I'"), views: await count(source, "'v','m'"),
    functions: Number(await server.psql(source, `SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE ${ours} AND NOT EXISTS (SELECT FROM pg_depend d WHERE d.objid = p.oid AND d.deptype = 'e')`)),
  };
  const step = async (title, action, expected = 0) => {
    const start = Date.now();
    const answer = await action();
    result.seconds[title] = (Date.now() - start) / 1000;
    writeFileSync(join(work, `${title}.out`), answer.stdout);
    writeFileSync(join(work, `${title}.err`), answer.stderr);
    result.megabytes = Math.max(result.megabytes, Math.round(answer.memory));
    if (result.seconds[title] > maximumSeconds) result.problems.push(`${title}: ${result.seconds[title]} seconds`);
    if (answer.memory > maximumMegabytes) result.problems.push(`${title}: ${Math.round(answer.memory)} MB`);
    if (answer.code !== expected) result.problems.push(`${title}: exit code ${answer.code}`);
    return answer.code === expected;
  };
  const compare = async (title, database, from = output) => {
    if (!await step(title, () => pgdt('compare', '--source', from, '--target', server.connection(database), '--output', 'json'))) return;
    const { differences, unverifiable = [] } = JSON.parse(readFileSync(join(work, `${title}.out`), 'utf8'));
    // Someone added these constraints with NOT VALID and never validated them. A project cannot want that: the difference is real.
    const isExpected = ({ kind, element, properties, children = [] }) => kind === 'alter' && properties.length + children.length > 0
      && properties.every(({ property }) => element.startsWith('constraint:') && property === 'isNotValidated') && children.every(isExpected);
    const real = differences.filter(difference => database !== source || !isExpected(difference));
    result[title] = { differences: real.length, notValidated: differences.length - real.length, unverifiable: unverifiable.length };
    if (real.length + unverifiable.length > 0) result.problems.push(`${title}: ${real.length} differences, ${unverifiable.length} unverifiable. ${real.slice(0, 5).map(({ element }) => element).join(', ')}`);
  };
  const project = join(work, name);
  const output = join(project, 'bin', 'Debug', `${name}.pgpac`);
  const publish = (...options) => pgdt('publish', '--source', output, '--target', server.connection(copy), '--output', 'json', ...options);

  if (await step('import', () => pgdt('import', '--connection', server.connection(source), '--output-directory', project, '--output', 'json'))) {
    result.unsupported = JSON.parse(readFileSync(join(work, 'import.out'), 'utf8')).unsupported;
    if (await step('build', () => run('dotnet', ['build', project, '-nologo'], { cwd: work }))) {
      await compare('compare', source);
      if (await step('publish', () => publish())) {
        await compare('published', copy);
        await server.psql(copy, damage);
        if (await step('repair', () => publish('--drop-objects-not-in-source', '--block-on-possible-data-loss=false'))) {
          result.repairs = JSON.parse(readFileSync(join(work, 'repair.out'), 'utf8')).steps;
          await compare('repaired', copy);
        }
      }
    }
  }
  // A copy without a project.
  const extracted = join(work, 'extracted.pgpac');
  if (await step('extract', () => pgdt('extract', '--connection', server.connection(source), '--output-file', extracted))
    && await step('copy', () => pgdt('publish', '--source', extracted, '--target', server.connection(second)))) await compare('copied', second, extracted);
  // What PGDT does not read is on no side of a comparison.
  if (refused.length > 0) result.problems.push(`PostgreSQL refused statements of the application: ${refused.length}. ${refused[0]}`);
  const unread = (result.unsupported ?? []).filter(({ code }) => code !== 'PGDT0032');
  if (unread.length > 0) result.problems.push(`import: ${unread.length} objects that PGDT does not read. ${unread[0].message}`);
  for (const database of [source, copy, second]) await server.psql('postgres', `DROP DATABASE ${database}`);
  writeFileSync(join(folder, `${name}-${version}.json`), JSON.stringify(result, null, 2));
  console.log(`${result.problems.length === 0 ? 'ok  ' : 'FAIL'} PostgreSQL ${version} ${name}: ${result.tables} tables, ${Object.entries(result.seconds).map(([title, time]) => `${title} ${time.toFixed(1)}`).join(', ')}, ${result.megabytes} MB`);
  result.problems.forEach(problem => console.log(`       ${problem}`));
  return result.problems.length === 0;
}

/** Every file that PGDT writes from a database, by its name. */
async function writeAll(name, culture, server) {
  const work = join(folder, `${name}-${culture}`);
  rmSync(work, { recursive: true, force: true });
  mkdirSync(work, { recursive: true });
  // The same folder and the same time for all of them: only the culture changes.
  const env = { LANG: `${culture.replace('-', '_')}.UTF-8`, LC_ALL: `${culture.replace('-', '_')}.UTF-8` };
  const cli = join(root, 'artifacts', 'bin', 'PGDT.Cli', 'release', 'PGDT.Cli.dll');
  const project = join(work, name);
  const output = join(project, 'bin', 'Debug', `${name}.pgpac`);
  const steps = {
    import: ['dotnet', [cli, 'import', '--connection', server.connection(name), '--output-directory', project, '--output', 'json']],
    build: ['dotnet', ['build', project, '-nologo', '-v', 'quiet']],
    extract: ['dotnet', [cli, 'extract', '--connection', server.connection(name), '--output-file', join(work, 'extract.pgpac')]],
    script: ['dotnet', [cli, 'script', '--source', output, '--target', server.connection('empty')]],
    report: ['dotnet', [cli, 'report', '--source', output, '--target', server.connection('empty'), '--output', 'json']],
    compare: ['dotnet', [cli, 'compare', '--source', output, '--target', server.connection('empty'), '--output', 'json']],
  };
  for (const [title, [program, args]] of Object.entries(steps)) {
    const answer = await run(program, args, { env, cwd: work });
    if (answer.code !== 0) throw new Error(`${title} in ${culture}: exit code ${answer.code}. ${answer.stderr.slice(0, 300)}`);
    if (title !== 'build') writeFileSync(join(work, `${title}.txt`), answer.stdout.replaceAll(work, ''));
  }

  return new Map(readdirSync(work, { recursive: true, withFileTypes: true }).filter(file => file.isFile()).map(file => join(file.parentPath, file.name))
    .filter(file => !file.includes(`${name}/obj/`)).map(file => [file.slice(work.length + 1), readFileSync(file)]));
}

/** Turkish has another I, and French another comma: nothing that PGDT writes depends on them. */
async function checkCultures(name, server) {
  await server.psql('postgres', `CREATE DATABASE ${name}`);
  await run('docker', ['exec', '-i', server.name, 'psql', '-XqU', user, '-d', name], { input: join(folder, `${name}.sql`) });
  const [expected, ...others] = [await writeAll(name, 'en-US', server), await writeAll(name, 'fr-FR', server), await writeAll(name, 'tr-TR', server)];
  const wrong = others.flatMap(other => [...new Set([...expected.keys(), ...other.keys()])].filter(file => !expected.get(file)?.equals(other.get(file) ?? Buffer.alloc(0))));
  await server.psql('postgres', `DROP DATABASE ${name}`);
  console.log(`${wrong.length === 0 ? 'ok  ' : 'FAIL'} ${name}: ${expected.size} files${wrong.length === 0 ? '' : ` ${wrong.slice(0, 5).join(', ')}`}`);
  return wrong.length === 0;
}

mkdirSync(folder, { recursive: true });
const missing = command === 'check' || command === 'cultures' ? names.filter(name => !existsSync(join(folder, `${name}.sql`))) : [];
let isRight = missing.length === 0;
for (const name of missing) {
  console.log(`FAIL ${name}: run "node eng/corpus.mjs schemas ${name}" first`);
  names.splice(names.indexOf(name), 1);
}
if (command === 'schemas') {
  // The oldest version: every other one reads its dumps.
  await withPostgres(15, async server => {
    for (const name of names) {
      try { await makeSchema(name, server); console.log(`ok   ${name}`); } catch (error) { console.log(`FAIL ${name}: ${error.message}`); isRight = false; }
    }
  });
} else if (command === 'check' || command === 'cultures') {
  // The SDK of this build, and not one of the same version that the machine already has.
  rmSync(join(folder, 'packages'), { recursive: true, force: true });
  writeFileSync(join(folder, 'nuget.config'), `<configuration>
  <config><add key="globalPackagesFolder" value="${join(folder, 'packages')}" /></config>
  <packageSources><clear /><add key="local" value="${join(root, 'artifacts', 'local-feed')}" /></packageSources>
  <packageSourceMapping><clear /></packageSourceMapping>
</configuration>\n`);
  // The projects are not those of this repository.
  for (const file of ['Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props']) writeFileSync(join(folder, file), '<Project />\n');
  if (command === 'cultures') {
    await withPostgres(18, async server => {
      await server.psql('postgres', 'CREATE DATABASE empty');
      for (const name of names) isRight = await checkCultures(name, server) && isRight;
    });
    versions = [];
  }

  for (const version of versions) {
    await withPostgres(version, async server => {
      for (const name of names) {
        try { isRight = await checkOne(name, version, server) && isRight; } catch (error) {
          console.log(`FAIL PostgreSQL ${version} ${name}: ${error.message}`);
          writeFileSync(join(folder, `${name}-${version}.json`), JSON.stringify({ name, version, problems: [error.message] }));
          isRight = false;
        }
      }
    });
  }
} else if (command === 'table') {
  const results = readdirSync(folder).filter(file => /-\d+\.json$/.test(file)).map(file => JSON.parse(readFileSync(join(folder, file), 'utf8')));
  const cell = one => one === undefined ? 'not tried' : one.problems.length > 0 ? 'fails' : one.compare?.notValidated > 0 ? 'yes ¹' : 'yes';
  const rows = Object.entries(corpus).map(([name, { about, license }]) => {
    const own = results.filter(result => result.name === name);
    const { tables = '?', indexes = '?', views = '?', functions = '?' } = own.findLast(({ tables }) => tables !== undefined) ?? {};
    return `| ${about} | ${license} | ${tables.toLocaleString('en-US')} | ${indexes.toLocaleString('en-US')} | ${views.toLocaleString('en-US')} | ${functions.toLocaleString('en-US')} | ${versions.map(version => cell(own.find(result => result.version === version))).join(' | ')} |`;
  });
  const page = join(root, 'docs', 'user', 'compatibility.md');
  const text = readFileSync(page, 'utf8');
  const [start, end] = ['<!-- eng/corpus.mjs writes this table -->\n', '\n<!-- end of the table -->'];
  writeFileSync(page, text.slice(0, text.indexOf(start) + start.length)
    + `\n| Application | License | Tables | Indexes | Views | Functions | ${versions.map(version => `PostgreSQL ${version}`).join(' | ')} |\n|---|---|--:|--:|--:|--:|${versions.map(() => '---|').join('')}\n${rows.join('\n')}\n` + text.slice(text.indexOf(end)));
} else {
  throw new Error('Usage: node eng/corpus.mjs schemas|check|cultures|table');
}
process.exitCode = isRight ? 0 : 1;
