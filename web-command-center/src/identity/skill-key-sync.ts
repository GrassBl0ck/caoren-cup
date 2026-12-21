import type { LobbyIdentityService } from './identity-service';

// Per-process HUD hints only. Never include keybinds in public room state or account records.
const lifetime = 90_000;
type Hint = { identityId: string; keys: (string | null)[]; expires: number };
const hints = new WeakMap<LobbyIdentityService, Map<string, Hint>>();
const keyNames = new Set([
    'ENTER', 'BACKSPACE', 'TAB', 'SPACE', 'INS', 'HOME', 'PGUP', 'DEL', 'END', 'PGDN',
    'UPARROW', 'DOWNARROW', 'LEFTARROW', 'RIGHTARROW', 'CTRL', 'SHIFT', 'ALT', 'RCTRL', 'RSHIFT', 'RALT',
    'CAPSLOCK', '-', '=', '[', ']', 'SEMICOLON', "'", ',', '.', '/', 'MOUSE3', 'MOUSE4', 'MOUSE5',
    'MWHEELUP', 'MWHEELDOWN', 'KP_DIVIDE', 'KP_MULTIPLY', 'KP_MINUS', 'KP_PLUS', 'KP_ENTER', 'KP_DEL',
]);
function validKey(value: unknown): boolean {
    return value === null || value === '' || (typeof value === 'string' &&
        (keyNames.has(value) || /^(?:[A-Z0-9]|F[1-9]|F1[0-2]|KP_[0-9])$/.test(value)));
}

export function updateSkillKeys(service: LobbyIdentityService, identityId: string, steamId: string,
    keys: unknown, now = Date.now()): boolean {
    if (keys === null) {
        hints.get(service)?.delete(steamId);
        return true;
    }
    if (!Array.isArray(keys) || keys.length !== 3 || !keys.every(validKey)) return false;
    const assigned = keys.filter(Boolean);
    if (new Set(assigned).size !== assigned.length) return false;
    let entries = hints.get(service);
    if (!entries) {
        entries = new Map();
        hints.set(service, entries);
    }
    for (const [id, entry] of entries) if (entry.expires <= now) entries.delete(id);
    entries.set(steamId, { identityId, keys: keys.slice(), expires: now + lifetime });
    return true;
}

export function connectedSkillKeys(service: LobbyIdentityService, accounts: Record<string, string | null>, now = Date.now()) {
    const entries = hints.get(service);
    const result: Record<string, (string | null)[]> = {};
    if (!entries) return result;
    for (const [id, owner] of Object.entries(accounts)) {
        const hint = entries.get(id);
        if (!hint) continue;
        // The first heartbeat can arrive before Steam authorization. Never send pending hints.
        if (owner === null && hint.expires > now) continue;
        if (hint.expires <= now || owner !== hint.identityId) entries.delete(id);
        else result[id] = hint.keys;
    }
    return result;
}
