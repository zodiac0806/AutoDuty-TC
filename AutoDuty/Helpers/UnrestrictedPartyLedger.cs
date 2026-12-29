namespace AutoDuty.Helpers
{
    /// <summary>
    /// 遊戲「解除限制」欄位的還原帳（純邏輯，不碰原生記憶體；讀寫欄位由 <see cref="QueueHelper"/> 負責）。
    /// 契約：只在 AutoDuty 改寫前記原值；結算時欄位仍是 AutoDuty 寫的值、且是同一角色，才回報要還原。
    /// 不是執行緒安全的，只在框架執行緒用。
    /// </summary>
    internal sealed class UnrestrictedPartyLedger
    {
        internal enum Decision { Nothing, Restore, ChangedByOthers, OtherCharacter }

        private bool? _original;
        private bool _written;
        private ulong _contentId;

        internal bool HasPending => _original != null;

        internal void OnWrite(bool current, bool value, ulong contentId)
        {
            // 帳上已有原值時沿用（同一輪重寫不能把自己寫的值當原值）；欄位已不是我們寫的值＝別人改過，改以現值為準。
            if (_original == null || _contentId != contentId || current != _written)
            {
                _original  = current;
                _contentId = contentId;
            }
            _written = value;
        }

        /// <summary>結算並清帳；不論結果都清，不重試。</summary>
        internal Decision Settle(bool current, ulong contentId, out bool original)
        {
            original = _original ?? current;
            if (_original == null)
                return Decision.Nothing;

            _original = null;
            if (contentId != _contentId)
                return Decision.OtherCharacter;
            if (current != _written)
                return Decision.ChangedByOthers;
            return current == original ? Decision.Nothing : Decision.Restore;
        }

        internal void Drop() => _original = null;
    }
}
