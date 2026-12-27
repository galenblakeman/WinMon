import test, { after } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { createGitHubClient, run, status } from './submit-winget.mjs';

const root = mkdtempSync(join(tmpdir(), 'winmon-winget-'));
after(() => rmSync(root, { recursive: true, force: true }));
const args = ['-NoProfile', '-File', 'tools/New-WinGetManifest.ps1', '-Version', '9.8.7', '-OutputDirectory', root];
const assets = ['', 'Cli', 'Mcp'].map(component => {
    const name = ['WinMon', component, '9.8.7-Setup-x64.exe'].filter(Boolean).join('-');
    writeFileSync(join(root, name), name);
    args.push('-' + component + 'InstallerPath', join(root, name));
    return {
        browser_download_url: 'https://github.com/galenblakeman/WinMon/releases/download/v9.8.7/' + name,
        state: 'uploaded', digest: 'sha256:' + createHash('sha256').update(name).digest('hex')
    };
});
execFileSync('pwsh', args);
const release = { tag_name: 'v9.8.7', assets };

function fixture() {
    const prs = [], trees = [], refs = new Map();
    function api(path, body) {
        if (path.endsWith('/git/ref/heads/master')) return { object: { sha: 'base' } };
        if (path.endsWith('/git/commits/base')) return { sha: 'base', tree: { sha: 'original' } };
        if (path.includes('/pulls?')) {
            const head = new URL('https://api.github.test' + path).searchParams.get('head');
            return prs.filter(p => p.head === head);
        }
        if (path.includes('/contents/')) return path.endsWith('/9.8.7') ? null : [{ type: 'dir', name: '9.8.6' }];
        if (path.includes('/git/ref/heads/')) return refs.get(path.split('/git/ref/')[1]);
        if (path.endsWith('/git/trees')) {
            assert.equal(body.base_tree, 'original');
            trees.push(body.tree);
            return { sha: 'tree' };
        }
        if (path.endsWith('/git/commits')) return { sha: 'commit' };
        if (path.endsWith('/git/refs')) return refs.set(body.ref.slice(5), { object: { sha: body.sha } });
        if (path.endsWith('/git/commits/commit')) return { parents: [{ sha: 'base' }], tree: { sha: 'tree' } };
        if (path === '/repos/microsoft/winget-pkgs/pulls') {
            const pr = { ...body, number: prs.length + 1, labels: [] };
            prs.push(pr);
            return pr;
        }
        throw Error('Unexpected request ' + path);
    }
    return { api, prs, trees };
}

test('submits only the desktop package and rechecks its PR on retry', async () => {
    const { api, prs, trees } = fixture();
    const rows = await run(release, root, api, 1);
    assert.deepEqual(rows, [{ id: 'GalenBlakeman.WinMon', number: 1, status: 'Pending' }]);
    assert.equal(trees[0].length, 3);
    assert.ok(trees[0].every(f => f.path.startsWith('manifests/g/GalenBlakeman/WinMon/9.8.7/')));
    assert.equal(prs[0].title, 'New version: GalenBlakeman.WinMon version 9.8.7');
    prs[0].labels = [{ name: 'Azure-Pipeline-Passed' }, { name: 'Validation-Completed' }];
    assert.equal((await run(release, root, api, 1))[0].status, 'Validation passed');
    prs[0].labels = [{ name: 'Azure-Pipeline-Failed' }];
    assert.match((await run(release, root, api, 1))[0].error, /Failed/);
    prs[0].merged_at = 'today';
    assert.equal((await run(release, root, api, 1))[0].status, 'Merged');
    assert.equal(prs.length, 1);
    assert.equal(trees.length, 1);
});

test('rejects unpublished releases and mismatched installer digests', async () => {
    const { api, prs } = fixture();
    await assert.rejects(run({ ...release, draft: true }, root, api, 1), /stable/);
    await assert.rejects(run({ ...release, prerelease: true }, root, api, 1), /stable/);
    const rows = await run({ ...release, assets: [{ ...assets[0], digest: assets[1].digest }] }, root, api, 1);
    assert.match(rows[0].error, /SHA-256/);
    assert.equal(prs.length, 0);
});

test('recovers interrupted submissions and skips catalogued versions', async () => {
    const { api, prs } = fixture();
    const interrupted = (path, body) => {
        if (path.endsWith('/pulls')) throw Error('Interrupted');
        return api(path, body);
    };
    assert.match((await run(release, root, interrupted, 1))[0].error, /Interrupted/);
    const catalogued = await run(release, root, (path, body) => path.endsWith('/WinMon/9.8.7') ? [{}] : api(path, body), 1);
    assert.equal(catalogued[0].status, 'Already in catalog');
    assert.equal(prs.length, 0);
    assert.equal((await run(release, root, api, 1))[0].status, 'Pending');
    assert.equal(prs.length, 1);
});

test('reconciles lost branch and pull request creation responses', async () => {
    const { api, prs } = fixture();
    const uncertain = (path, body, optional) => {
        if (path.endsWith('/git/refs') || path === '/repos/microsoft/winget-pkgs/pulls') {
            api(path, body, optional);
            const error = Error('response lost');
            error.status = 422;
            throw error;
        }
        return api(path, body, optional);
    };
    const rows = await run(release, root, uncertain, 1);
    assert.deepEqual(rows, [{ id: 'GalenBlakeman.WinMon', number: 1, status: 'Pending' }]);
    assert.equal(prs.length, 1);
});

test('classifies validation success, failure and pending labels', () => {
    assert.equal(status({ state: 'open', labels: [
        { name: 'Azure-Pipeline-Passed' }, { name: 'Validation-Completed' }
    ] }), 'Validation passed');
    assert.equal(status({ state: 'open', labels: [{ name: 'Needs-Attention' }] }), 'Pending');
    assert.throws(() => status({ state: 'open', labels: [{ name: 'Validation-Hash-Verification-Failed' }] }),
        /needs attention/);
    assert.throws(() => status({ state: 'open', labels: [{ name: 'Needs-Author-Feedback' }] }),
        /Needs-Author-Feedback/);
    assert.throws(() => status({ state: 'closed', labels: [] }), /Closed without merge/);
});

test('retries transient and rate-limited GitHub API responses', async () => {
    const responses = [
        new Response(JSON.stringify({ message: 'busy' }), { status: 503 }),
        new Response(JSON.stringify({ message: 'limited' }), {
            status: 403, headers: { 'retry-after': '2', 'x-ratelimit-remaining': '0' }
        }),
        new Response(JSON.stringify({ message: 'secondary rate limit' }), { status: 403 }),
        new Response(JSON.stringify({ ok: true }), { status: 200 })
    ];
    const delays = [];
    const client = createGitHubClient(async () => responses.shift(), async delay => delays.push(delay));
    assert.deepEqual(await client('/test'), { ok: true });
    assert.deepEqual(delays, [1000, 2000, 4000]);
});
