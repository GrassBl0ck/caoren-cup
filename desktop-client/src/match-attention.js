class MatchAttention {
  constructor(isForeground, flash) {
    this.isForeground = isForeground;
    this.flash = flash;
    this.seen = new Set();
  }

  consider(matchId, action) {
    if (matchId !== this.matchId) {
      this.matchId = matchId;
      this.seen.clear();
    }
    if (this.seen.has(action)) return;
    this.seen.add(action);
    if (!this.isForeground()) this.flash();
  }
}

module.exports = { MatchAttention };
