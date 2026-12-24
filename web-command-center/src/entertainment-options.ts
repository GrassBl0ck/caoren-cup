// Stable keys only. Keep server validation independent of browser assets.
const cards = [
  { quality: '蓝', ids: 'extra_jump root_bomb nuke grenade_reserve flash_to_he smoke_train smoke_haste friendly_medic chicken_growth magazine_repeat mobile_accuracy last_chance death_bombs fast_trigger grenade_refund smoke_supply smoke_regen incendiary_immunity'.split(' ') },
  { quality: '紫', ids: 'quick_dash light_engine shadow_cloak earth_wall bounce_missile cluster_he blood_he toxic_smoke repulsor attractor quick_scrape tank_engine pistol_master half_life extra_trajectories flash_chain blind_monk kinetic_hit kill_he ammo_coupon field_repair soft_landing army_together stable_armor ghost_delivery flash_retaliation recoil_control knife_accel gun_bleed'.split(' ') },
  { quality: '金', ids: 'battering_ram ender_pearl hit_swap grenade_split fire_feast black_hole ant old_era chicken_charge death_insurance damage_rewind death_return duel_domain combat_overdrive arsenal team_rescue lifesteal time_resist diagonal_speed sniper_specialist wager best_partners combat_insight leg_hit'.split(' ') },
];
const pools = new Map<string, Set<string>>([
  ['css_random_cards', new Set(cards.flatMap(group => group.ids))],
  ['css_chaos_games', new Set('F01 F02 F03 F04 F05 F06 F07 F08 F09 F10 F11 F12 F13 F14 F15 F16 F17 F18 F19 F20 F21 F22 F23 F24 F25 F26 F27 F28 F29 F30 F31 F32 F33 F34 F35 F36 F37 F38 F39 F40 F41 F42'.split(' '))],
  ['css_chaos_mods', new Set('M04 M05 M06 M07 M09 M10 M11 M12 M14 M15 M16 M17 M18 M19 M21 M24 W01 W02 W04 W05 W07 W08 W12 W14 W16 W17 W18 G01 G04 G05 G07 G09 G10 G11 G12 G13 H01 H04 H05 H06 H07 H08 H10 H11 H13 H14 H18 H22 E03 E05 E07 T01 T07 T10 T11 T12'.split(' '))],
]);

export function validPool(key: string, value: string): boolean {
  const allowed = pools.get(key);
  if (!allowed) return false;
  if (value === 'all' || (key === 'css_chaos_mods' && value === 'none')) return true;
  const ids = value.split('.');
  return ids.length >= (key === 'css_random_cards' ? 3 : 1)
    && new Set(ids).size === ids.length && ids.every(id => allowed.has(id));
}

export function validWeights(value: string): boolean {
  const weights = value.split('.');
  return weights.length === 5 && weights.every(weight => /^(0|[1-9][0-9]?|100)$/.test(weight))
    && weights.reduce((sum, weight) => sum + Number(weight), 0) === 100;
}

export function poolNotice(pool?: string): string | undefined {
  if (!pool || pool === 'all') return;
  const selected = new Set(pool.split('.'));
  const missing = cards.filter(group => !group.ids.some(id => selected.has(id))).map(group => group.quality);
  if (!missing.length && selected.size === cards.flatMap(group => group.ids).length) return;
  const message = missing.length ? '已禁用' + missing.join('、') + '色品质，抽取概率将重新分配。' : '';
  return '本局启用 ' + selected.size + ' 张强化卡。' + message
    + (missing.includes('蓝') ? '取消首蓝保底。' : '保留首蓝保底。') + '无法满足的保底将跳过。';
}
