// Select one namespace per deployment. Never fall back to another site's session.
const prefix = process.env.CAOREN_STAGE_COOKIES === '1' ? 'caoren_stage_' : 'caoren_';
export const PLAYER_CENTER_COOKIE = prefix + 'player_center';
export const STEAM_FLOW_COOKIE = prefix + 'steam_flow';

export function readPlayerCookie(header?: string): string {
    const prefix = PLAYER_CENTER_COOKIE + '=';
    for (const part of (header || '').split(';')) {
        const value = part.trim();
        if (!value.startsWith(prefix)) continue;
        try { return decodeURIComponent(value.slice(prefix.length)); }
        catch { return ''; }
    }
    return '';
}
