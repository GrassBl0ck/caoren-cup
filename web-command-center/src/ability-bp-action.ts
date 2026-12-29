import { authorizeAbilitySocketAction, type AbilitySocketAction } from './ability-socket-policy';
import { confirmAbilityBan, confirmAbilityChoice, updateAbilityBanSelection, updateAbilityChoice } from './ability-draft-service';
import type { AbilityId, GameSession, Player, RuleResult } from './types';

export function matchesAbilitySelection(expected: unknown, selected: readonly string[]): boolean {
    return Array.isArray(expected) && expected.length === selected.length && selected.every(id => expected.includes(id));
}

export function applyAbilityBpAction(
    session: GameSession, actor: Player | undefined, action: AbilitySocketAction, input: unknown, now = Date.now(),
): RuleResult {
    const auth = authorizeAbilitySocketAction({
        event: action, actor, payload: input, phase: session.phase,
        banState: session.abilityBanState, draftState: session.abilityDraftState,
    });
    if (!auth.allowed) return { ok: false, code: auth.code, message: auth.message };
    const playerId = actor!.playerId;
    const data = input as { selectedAbilityIds?: AbilityId[]; abilityId?: AbilityId; expectedSelection?: unknown };
    const deadline = action === 'ABILITY_BAN_UPDATE' || action === 'ABILITY_BAN_CONFIRM'
        ? (session.abilityBanState?.resolvedAbilityIds ? undefined : session.abilityBanState?.timeoutAt)
        : session.abilityDraftState?.timeoutAt;
    if (!deadline || now >= deadline)
        return { ok: false, code: 'ABILITY_TURN_EXPIRED', message: '本轮异能禁选已到时，请查看最新阶段。' };
    // Cached clients omit the expected selection. Newer screens must never confirm an unseen change.
    if (data.expectedSelection !== undefined) {
        const pick = session.abilityDraftState?.choices[playerId];
        const current = action === 'ABILITY_PICK_CONFIRM' || action === 'ABILITY_PICK_UPDATE'
            ? (pick ? [pick] : []) : session.abilityBanState?.selections[playerId] ?? [];
        if (!matchesAbilitySelection(data.expectedSelection, current))
            return { ok: false, code: 'ABILITY_SELECTION_CHANGED', message: '你的选择已在另一入口更新，请查看后再确认。' };
    }
    switch (action) {
        case 'ABILITY_BAN_UPDATE': return updateAbilityBanSelection(session.abilityBanState!, playerId, data.selectedAbilityIds!);
        case 'ABILITY_BAN_CONFIRM': return confirmAbilityBan(session.abilityBanState!, playerId);
        case 'ABILITY_PICK_UPDATE': return updateAbilityChoice(session.abilityDraftState!, playerId, data.abilityId!);
        case 'ABILITY_PICK_CONFIRM': return confirmAbilityChoice(session.abilityDraftState!, playerId);
    }
}
