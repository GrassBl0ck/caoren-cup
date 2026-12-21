import { createHash, createPublicKey, verify } from 'node:crypto';
import { readFile, stat } from 'node:fs/promises';

export interface UpdateFiles {
    manifest: string;
    publicKey: string;
    executable: string;
}

// A misconfigured release must not become a forced update that no client can install.
export function signedDesktopRelease(files: UpdateFiles) {
    let cached: { key: string; metadata: object } | undefined;
    return async (version: string, minimum: string) => {
        const paths = [files.manifest, files.publicKey, files.executable];
        const stats = await Promise.all(paths.map(file => stat(file, { bigint: true })));
        if (stats.some(s => !s.isFile() || !s.size) ||
            stats[0].size > 16384n || stats[1].size > 8192n || stats[2].size > 16n * 1024n * 1024n)
            throw new Error('invalid_update_files');
        const fingerprint = stats.map(s => [s.ino, s.ctimeNs, s.mtimeNs, s.size].join(':')).join('/');
        const key = [version, minimum, fingerprint].join('/');
        if (cached?.key === key) return cached.metadata;
        const [raw, pem, payload] = await Promise.all(paths.map(file => readFile(file)));
        const manifest = JSON.parse(raw.toString('utf8'));
        const patch = manifest.patch;
        if (!version || minimum !== version || version !== manifest.version || minimum !== manifest.minimumVersion ||
            patch?.bytes !== payload.length || createHash('sha256').update(payload).digest('hex') !== patch.sha256 ||
            typeof patch.signature !== 'string') throw new Error('invalid_update_manifest');
        const publicKey = createPublicKey(pem);
        const message = Buffer.from(['CaorenCup-Win64', version, patch.bytes, patch.sha256].join('\n'));
        if (publicKey.asymmetricKeyType !== 'ed25519' ||
            !verify(null, message, publicKey, Buffer.from(patch.signature, 'base64')))
            throw new Error('invalid_update_signature');
        const metadata = { bytes: patch.bytes, sha256: patch.sha256, signature: patch.signature };
        cached = { key, metadata };
        return metadata;
    };
}
