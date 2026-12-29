import assert from 'node:assert/strict';
import test from 'node:test';
import { readFileSync } from 'node:fs';
import { validPool, poolNotice } from './entertainment-options';
import {
  GAME_MODE_MANIFESTS,
  normalizeGameModeId,
  normalizeGameModeOverrides,
  validateModeCvar,
  isLoadedGameMode,
} from './game-mode';
import { getGameModeRoundRules, getRoundOutcome } from './game-mode-rounds';
import { createInitialSession } from './session-manager';

test('new sessions use an available gamemode manifest', () => {
  assert.equal(GAME_MODE_MANIFESTS.competitive.availability, 'available');
  assert.equal(GAME_MODE_MANIFESTS.rush.requiredMap, 'rush_001');
  assert.equal(GAME_MODE_MANIFESTS.ability.availability, 'available');
  assert.equal(createInitialSession().matchOptions.gameModeWarmupSeconds, 20);
  assert.ok(Object.values(GAME_MODE_MANIFESTS).every(mode => mode.defaultWarmupSeconds === 20));
});

test('random requires a loaded provider and rejects fixed-rule overrides', () => {
  const settings = GAME_MODE_MANIFESTS.random.cvars;
  assert.equal(settings.find(item => item.name === 'mp_freezetime')?.defaultValue, '25');
  assert.equal(settings.some(item => item.name === 'sv_voiceenable'), false);
  assert.equal(settings.find(item => item.name === 'mp_startmoney')?.defaultValue, '0');
  assert.deepEqual(normalizeGameModeOverrides('random', { mp_freezetime: '10', sv_voiceenable: '1' }), {});
  assert.equal(normalizeGameModeId('random'), 'random');
  assert.equal(isLoadedGameMode('random'), false);
  assert.equal(isLoadedGameMode('random', ['competitive']), false);
  assert.equal(isLoadedGameMode('random', ['random']), true);
  assert.deepEqual(normalizeGameModeOverrides('random', { mp_maxrounds: '13', mp_halftime: '0', mp_startmoney: '16000' }), {});
  const rules = getGameModeRoundRules('random', { gameModeCvarOverrides: { mp_maxrounds: '13', mp_halftime: '0' } });
  assert.equal(rules.maxRounds, 24);
  assert.equal(rules.halftimeRound, 13);
  assert.equal(rules.halftimeEnabled, true);
});

test('random plays all 24 rounds and ties do not pick a winner', () => {
  const rules = getGameModeRoundRules('random', {});
  for (const [a, b] of [[13, 0], [20, 3], [12, 0]])
    assert.deepEqual(getRoundOutcome(rules, a, b, a + b), { finished: false, winner: null });
  assert.deepEqual(getRoundOutcome(rules, 24, 0, 24), { finished: true, winner: 'A' });
  assert.deepEqual(getRoundOutcome(rules, 11, 13, 24), { finished: true, winner: 'B' });
  assert.deepEqual(getRoundOutcome(rules, 12, 12, 24), { finished: true, winner: null });
  assert.deepEqual(getRoundOutcome(getGameModeRoundRules('competitive', {}), 13, 0, 13), { finished: true, winner: 'A' });
  assert.deepEqual(getRoundOutcome(getGameModeRoundRules('rush', {}), 8, 0, 8), { finished: true, winner: 'A' });
  const duel = getGameModeRoundRules('duel', {});
  assert.equal(getRoundOutcome(duel, 13, 0, 13).finished, false);
  assert.equal(getRoundOutcome(duel, 20, 16, 36).winner, 'A');
});

test('legacy options migrate without making competitive undercover by default', () => {
  assert.equal(normalizeGameModeId(undefined, { undercoverModeEnabled: false }), 'competitive');
  assert.equal(normalizeGameModeId(undefined, { undercoverModeEnabled: true }), 'undercover');
  assert.equal(normalizeGameModeId(undefined, { unbalancedModeEnabled: true }), 'unbalanced');
});

test('mode cvar overrides are allowlisted and range checked', () => {
  const overrides = normalizeGameModeOverrides('competitive', {
    mp_freezetime: '30',
    mp_maxrounds: '999',
    sv_cheats: '1',
  });
  assert.deepEqual(overrides, { mp_freezetime: '30' });
  const definition = GAME_MODE_MANIFESTS.competitive.cvars.find(item => item.name === 'mp_freezetime')!;
  assert.equal(validateModeCvar(definition, '61'), false);
  assert.equal(validateModeCvar(definition, '15'), true);
});


test('round monitoring follows Gamemode max rounds and halftime rules', () => {
  assert.deepEqual(getGameModeRoundRules('competitive', { gameModeId: 'competitive' }), {
    isDuel: false,
    maxRounds: 24,
    winTarget: 13,
    halftimeEnabled: true,
    halftimeRound: 13,
  });
  assert.deepEqual(getGameModeRoundRules('rush', { gameModeId: 'rush' }), {
    isDuel: false,
    maxRounds: 15,
    winTarget: 8,
    halftimeEnabled: true,
    halftimeRound: 9,
  });
  assert.deepEqual(getGameModeRoundRules('duel', {
    gameModeId: 'duel',
    duelRounds: { pistol: 8, rifle: 16, sniper: 12 },
  }), {
    isDuel: true,
    maxRounds: 36,
    winTarget: 36,
    halftimeEnabled: false,
    halftimeRound: 0,
  });
});

test('unbalanced requires the provider and retains unequal roster rules', () => {
  assert.equal(isLoadedGameMode('unbalanced'), false);
  assert.equal(isLoadedGameMode('unbalanced', ['competitive']), false);
  assert.equal(isLoadedGameMode('unbalanced', ['unbalanced']), true);
});

test('infection is advertised only by a loaded provider and has no web-scored match', () => {
  assert.equal(normalizeGameModeId('infection'), 'infection');
  assert.equal(GAME_MODE_MANIFESTS.infection.requiredMap, undefined);
  assert.equal(isLoadedGameMode('infection'), false);
  assert.equal(isLoadedGameMode('infection', ['random']), false);
  assert.equal(isLoadedGameMode('infection', ['infection']), true);
  const gameModeCvarOverrides = normalizeGameModeOverrides('infection', { mp_roundtime_defuse: '1', mp_halftime: '1' });
  assert.deepEqual(gameModeCvarOverrides, {});
  const rules = getGameModeRoundRules('infection', { gameModeCvarOverrides });
  assert.equal(rules.halftimeEnabled, false);
  assert.deepEqual(getRoundOutcome(rules, 60, 0, 60), { finished: false, winner: null });
});

test('all field guide entries are accepted by the matching server pool', () => {
  const js = readFileSync('public/js/entertainment-catalog.js', 'utf8');
  const catalog: {
    cards: Array<{ key: string; quality: string }>;
    games: Array<{ id: string }>;
    modifiers: Array<{ id: string }>;
  } = JSON.parse(js.slice(js.indexOf('{'), js.lastIndexOf('}') + 1));
  const { cards, games, modifiers } = catalog;
  assert.deepEqual([cards.length, games.length, modifiers.length], [71, 42, 56]);
  const keys = cards.map(card => card.key).join('.');
  assert.ok(validPool('css_random_cards', keys));
  assert.equal(poolNotice(keys), undefined);
  const noBlue = cards.filter(card => card.quality !== 'B').map(card => card.key).join('.');
  assert.match(poolNotice(noBlue) ?? '', /取消首蓝保底/);
  assert.ok(validPool('css_chaos_games', games.map(game => game.id).join('.')));
  assert.ok(validPool('css_chaos_mods', modifiers.map(mod => mod.id).join('.')));
});

test('older competitive rooms marked as duel use duel round and halftime rules', () => {
  const rules = getGameModeRoundRules('competitive', { gameModeId: 'competitive', matchMode: 'duel' });
  assert.deepEqual(rules, getGameModeRoundRules('duel', {}));
  assert.equal(getRoundOutcome(rules, 13, 0, 13).finished, false);
});

test('all editable numeric options reject empty and non-decimal input, preserve bounds and round-trip', () => {
  for (const mode of Object.values(GAME_MODE_MANIFESTS)) {
    const values: Record<string, string> = {};
    for (const field of mode.cvars.filter(c => c.webEditable)) {
      if (field.type !== 'integer' && field.type !== 'decimal') continue;
      for (const value of ['', '  ', '0x1', 'NaN', 'Infinity']) {
        assert.equal(validateModeCvar(field, value), false, field.name + ':' + value);
      }
      if (field.type === 'integer') assert.equal(validateModeCvar(field, '1e0'), false);
      if (field.min !== undefined) {
        assert.equal(validateModeCvar(field, String(field.min)), true);
        assert.equal(validateModeCvar(field, String(field.min - 1)), false);
      }
      if (field.max !== undefined) {
        assert.equal(validateModeCvar(field, String(field.max)), true);
        assert.equal(validateModeCvar(field, String(field.max + 1)), false);
      }
      values[field.name] = field.defaultValue;
    }
    assert.deepEqual(normalizeGameModeOverrides(mode.id, values), values);
  }
  assert.deepEqual(normalizeGameModeOverrides('competitive', { mp_halftime: 'TRUE' }), { mp_halftime: 'true' });
});
