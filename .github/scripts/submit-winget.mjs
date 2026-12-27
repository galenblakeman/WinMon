import { readFileSync, appendFileSync } from 'node:fs';
import { join } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';
import { pathToFileURL } from 'node:url';

const upstream = '/repos/microsoft/winget-pkgs';
const fork = '/repos/galenblakeman/winget-pkgs';
const retryableStatuses = new Set([429, 500, 502, 503, 504]);

function retryDelay(response, attempt) {
    const retryAfterHeader = response.headers.get('retry-after');
    const retryAfter = Number(retryAfterHeader);
    if (retryAfterHeader !== null && Number.isFinite(retryAfter) && retryAfter >= 0)
        return Math.min(retryAfter * 1000, 60000);
    const reset = Number(response.headers.get('x-ratelimit-reset'));
    if (response.headers.get('x-ratelimit-remaining') === '0' && Number.isFinite(reset))
        return Math.min(Math.max(reset * 1000 - Date.now(), 1000), 60000);
    return 1000 * 2 ** attempt;
}

export function createGitHubClient(fetchImpl = fetch, sleepImpl = sleep) {
    return async function github(path, body, optional = false) {
        for (let attempt = 0; ; attempt++) {
            let response;
            try {
                response = await fetchImpl('https://api.github.com' + path, {
                    method: body === undefined ? 'GET' : 'POST',
                    headers: {
                        Accept: 'application/vnd.github+json',
                        Authorization: 'Bearer ' + process.env.WINGET_TOKEN,
                        'Content-Type': 'application/json',
                        'X-GitHub-Api-Version': '2022-11-28'
                    },
                    body: body === undefined ? undefined : JSON.stringify(body),
                    signal: AbortSignal.timeout(30000)
                });
            } catch (error) {
                if (attempt >= 3) throw error;
                await sleepImpl(1000 * 2 ** attempt);
                continue;
            }
            if (optional && response.status === 404) return null;
            if (response.ok) return response.json();
            const details = await response.json().catch(() => ({}));
            const rateLimited = response.status === 403 &&
                (response.headers.has('retry-after') || response.headers.get('x-ratelimit-remaining') === '0' ||
                    /rate limit|abuse/i.test(details.message ?? ''));
            if (attempt < 3 && (retryableStatuses.has(response.status) || rateLimited)) {
                await sleepImpl(retryDelay(response, attempt));
                continue;
            }
            const error = Error(path + ' HTTP ' + response.status + ' ' + (details.message ?? response.statusText));
            error.status = response.status;
            throw error;
        }
    };
}

const github = createGitHubClient();

function manifests(root, release, id, version) {
    const dir = 'manifests/g/' + id.replaceAll('.', '/') + '/' + version;
    const name = id.slice('GalenBlakeman.'.length).replace('.', '-') + '-' + version + '-Setup-x64.exe';
    const url = 'https://github.com/galenblakeman/WinMon/releases/download/v' + version + '/' + name;
    const asset = release.assets.find(a => a.browser_download_url === url && a.state === 'uploaded');
    const tree = ['.yaml', '.installer.yaml', '.locale.en-US.yaml'].map(suffix => {
        const path = dir + '/' + id + suffix;
        const content = readFileSync(join(root, path), 'utf8');
        const lines = content.split(/\r?\n/).map(line => line.trim());
        if (!lines.includes('PackageIdentifier: ' + id) || !lines.includes('PackageVersion: ' + version))
            throw Error('Unexpected manifest identity in ' + path);
        if (suffix === '.installer.yaml') {
            const hash = lines.find(l => l.startsWith('InstallerSha256: '))?.split(' ')[1];
            if (!lines.includes('InstallerUrl: ' + url) || !/^[a-f0-9]{64}$/i.test(hash) ||
                asset?.digest !== 'sha256:' + hash.toLowerCase())
                throw Error('Published URL or SHA-256 mismatch for ' + name);
        }
        return { path, mode: '100644', type: 'blob', content };
    });
    return { dir, tree };
}

async function submit(api, id, version, files, base) {
    const branch = 'winmon/' + id + '-' + version;
    const head = 'galenblakeman:' + branch;
    const query = '?state=all&head=' + encodeURIComponent(head) + '&base=master&per_page=100';
    const [existing] = await api(upstream + '/pulls' + query);
    if (existing) return existing;
    if (await api(upstream + '/contents/' + files.dir, undefined, true)) return null;

    const previous = await api(upstream + '/contents/' + files.dir.slice(0, files.dir.lastIndexOf('/')), undefined, true);
    const update = previous?.some(entry => entry.type === 'dir' && /^\d+\.\d+\.\d+$/.test(entry.name));
    const title = (update ? 'New version: ' : 'New package: ') + id + ' version ' + version;
    const ref = await api(fork + '/git/ref/heads/' + branch, undefined, true);
    if (!ref) {
        const tree = await api(fork + '/git/trees', { base_tree: base.tree.sha, tree: files.tree });
        const commit = await api(fork + '/git/commits', { message: title, tree: tree.sha, parents: [base.sha] });
        try {
            await api(fork + '/git/refs', { ref: 'refs/heads/' + branch, sha: commit.sha });
        } catch (error) {
            if (error.status !== 422) throw error;
            const recovered = await api(fork + '/git/ref/heads/' + branch, undefined, true);
            if (recovered?.object.sha !== commit.sha)
                throw Error('Inspect existing fork branch ' + branch + ' before retrying');
        }
    } else {
        // A previous attempt may have stopped between branch creation and opening the PR.
        const commit = await api(fork + '/git/commits/' + ref.object.sha);
        if (commit.parents?.length !== 1)
            throw Error('Inspect existing fork branch ' + branch + ' before retrying');
        const parent = await api(fork + '/git/commits/' + commit.parents[0].sha);
        const tree = await api(fork + '/git/trees', { base_tree: parent.tree.sha, tree: files.tree });
        if (commit.tree.sha !== tree.sha) throw Error('Inspect existing fork branch ' + branch + ' before retrying');
    }
    try {
        return await api(upstream + '/pulls', {
            title, head, base: 'master',
            body: 'Validated with winget validate. Installer SHA-256 matches the published asset for ' +
                'https://github.com/galenblakeman/WinMon/releases/tag/v' + version
        });
    } catch (error) {
        if (error.status !== 422) throw error;
        const [recovered] = await api(upstream + '/pulls' + query);
        if (recovered) return recovered;
        throw error;
    }
}

export function status(pr) {
    if (pr.merged_at) return 'Merged';
    if (pr.state === 'closed') throw Error('Closed without merge');
    const labels = pr.labels.map(l => l.name);
    const failure = labels.find(label =>
        ['Blocking-Issue', 'Needs-Author-Feedback', 'Needs-CLA', 'Author-Not-Authorized',
            'Author-Not-Verified', 'Validation-Domain'].includes(label) || label.startsWith('Policy-') ||
        /(?:^|-)Failed$|(?:^|-)Error$|(?:^|-)Invalid$/i.test(label));
    if (failure) throw Error('Validation needs attention (' + failure + ')');
    return labels.includes('Validation-Completed') && labels.includes('Azure-Pipeline-Passed')
        ? 'Validation passed' : 'Pending';
}

export async function run(release, root, api = github, attempts = 11) {
    if (release.draft || release.prerelease || !/^v\d+\.\d+\.\d+$/.test(release.tag_name))
        throw Error('Expected a published stable tag');
    const version = release.tag_name.slice(1);
    const base = await api(upstream + '/git/commits/' + (await api(upstream + '/git/ref/heads/master')).object.sha);
    const rows = [];
    // CLI and MCP are left out on purpose: ResourceMon is replacing WinMon, so they get no new listings.
    for (const id of ['GalenBlakeman.WinMon']) {
        const row = { id };
        rows.push(row);
        try {
            const pr = await submit(api, id, version, manifests(root, release, id, version), base);
            row.number = pr?.number;
            row.status = pr ? status(pr) : 'Already in catalog';
        } catch (error) {
            row.error = error.message;
        }
    }
    for (let i = 1; i < attempts && rows.some(r => r.status === 'Pending'); i++) {
        await sleep(60000);
        for (const row of rows.filter(r => r.status === 'Pending')) {
            try {
                row.status = status(await api(upstream + '/pulls/' + row.number));
            } catch (error) {
                row.status = undefined;
                row.error = error.message;
            }
        }
    }
    return rows;
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
    if (!process.env.WINGET_TOKEN) throw Error('Set WINGET_TOKEN in the release environment');
    const release = await github('/repos/galenblakeman/WinMon/releases/tags/' + process.env.GITHUB_REF_NAME);
    const rows = await run(release, join(process.env.RUNNER_TEMP, 'winget'));
    const summary = ['## WinGet submissions', '', '| Package | Pull request | Status |', '|---|---|---|'];
    for (const row of rows) {
        const link = row.number ? '[#' + row.number + '](https://github.com/microsoft/winget-pkgs/pull/' + row.number + ')' : '—';
        summary.push('| ' + row.id + ' | ' + link + ' | ' + (row.status ?? row.error) + ' |');
        if (row.error) {
            console.error('::error::' + row.id + ' ' + row.error);
            process.exitCode = 1;
        } else if (row.status === 'Pending') console.warn('::warning::Check validation later for ' + row.id);
    }
    appendFileSync(process.env.GITHUB_STEP_SUMMARY, summary.join('\n') + '\n');
}
