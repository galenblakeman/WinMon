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

test('submits isolated package trees and rechecks existing PRs on retry', async () => {
    const { api, prs, trees } = fixture();
    const rows = await run(release, root, api, 1);
    assert.deepEqual(rows.map(r => r.number), [1, 2, 3]);
    assert.equal(new Set(prs.map(p => p.head)).size, 3);
    for (const [i, row] of rows.entries()) {
        assert.equal(row.status, 'Pending');
        assert.equal(trees[i].length, 3);
        assert.ok(trees[i].every(f => f.path.startsWith('manifests/g/' + row.id.replaceAll('.', '/') + '/9.8.7/')));
        assert.equal(prs[i].title, 'New version: ' + row.id + ' version 9.8.7');
    }
    prs[0].labels = [{ name: 'Azure-Pipeline-Passed' }, { name: 'Validation-Completed' }];
    prs[1].labels = [{ name: 'Azure-Pipeline-Failed' }];
    prs[2].merged_at = 'today';
    const retry = await run(release, root, api, 1);
    assert.equal(retry[0].status, 'Validation passed');
    assert.match(retry[1].error, /Failed/);
    assert.equal(retry[2].status, 'Merged');
    assert.equal(prs.length, 3);
    assert.equal(trees.length, 3);
});

test('rejects unpublished releases and isolates mismatched installer digests', async () => {
    const { api, prs } = fixture();
    await assert.rejects(run({ ...release, draft: true }, root, api, 1), /stable/);
    await assert.rejects(run({ ...release, prerelease: true }, root, api, 1), /stable/);
    const rows = await run({ ...release, assets: [assets[0], { ...assets[1], digest: assets[0].digest }, assets[2]] }, root, api, 1);
    assert.match(rows[1].error, /SHA-256/);
    assert.equal(prs.length, 2);
});

test('recovers interrupted submissions and skips catalogued versions', async () => {
    const { api, prs } = fixture();
    const interrupted = (path, body) => {
        if (path.endsWith('/pulls')) throw Error('Interrupted');
        return api(path, body);
    };
    await run(release, root, interrupted, 1);
    const rows = await run(release, root, (path, body) => path.endsWith('/WinMon/9.8.7') ? [{}] : api(path, body), 1);
    assert.equal(rows[0].status, 'Already in catalog');
    assert.equal(prs.length, 2);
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
    assert.deepEqual(rows.map(row => row.number), [1, 2, 3]);
    assert.ok(rows.every(row => row.status === 'Pending'));
    assert.equal(prs.length, 3);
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
