const assert = require('node:assert/strict');
const test = require('node:test');
const { MatchAttention } = require('../src/match-attention');

test('foreground actions are consumed and background reminders flash once per match turn', () => {
  let foreground = true;
  let flashes = 0;
  const attention = new MatchAttention(() => foreground, () => { flashes++; });
  attention.consider('match-1', 'roll');
  foreground = false;
  attention.consider('match-1', 'roll');
  assert.equal(flashes, 0);
  attention.consider('match-1', 'map:A:1');
  attention.consider('match-1', 'map:A:1');
  attention.consider('match-1', 'map:A:3');
  attention.consider('match-1', 'map:A:1');
  assert.equal(flashes, 2);
  attention.consider('match-2', 'map:A:1');
  assert.equal(flashes, 3);
});
