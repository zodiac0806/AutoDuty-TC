using AutoDuty.Helpers;
using D = AutoDuty.Helpers.UnrestrictedPartyLedger.Decision;

// 離線測：遊戲「解除限制」欄位的還原帳（QueueHelper 結束報名時改回原值的判斷）。
// 用法：dotnet run --project tests/UnrestrictedParty

const ulong Me = 1001, Alt = 2002;
int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}

{
    var l = new UnrestrictedPartyLedger();
    Check(!l.HasPending, "沒改過 → 沒有帳");
    Check(l.Settle(false, Me, out _) == D.Nothing, "沒改過就結算 → 不動");
}
{
    var l = new UnrestrictedPartyLedger();
    l.OnWrite(current: false, value: true, Me);
    Check(l.HasPending, "改寫後有帳");
    Check(l.Settle(true, Me, out bool orig) == D.Restore && orig == false, "關→開 → 還原成關");
    Check(!l.HasPending, "結算後清帳");
    Check(l.Settle(true, Me, out _) == D.Nothing, "重複結算（Stop 連呼）→ 不再動");
}
{
    var l = new UnrestrictedPartyLedger();
    l.OnWrite(true, false, Me);
    l.OnWrite(false, false, Me);
    Check(l.Settle(false, Me, out bool orig) == D.Restore && orig == true, "同一輪重寫不把自己寫的值當原值");
}
{
    var l = new UnrestrictedPartyLedger();
    l.OnWrite(false, true, Me);
    Check(l.Settle(false, Me, out _) == D.ChangedByOthers, "欄位已不是我們寫的值 → 不改回");
}
{
    var l = new UnrestrictedPartyLedger();
    l.OnWrite(false, true, Me);
    Check(l.Settle(true, Alt, out _) == D.OtherCharacter, "換角色 → 不改回");
    Check(l.Settle(true, 0, out _) == D.Nothing, "OtherCharacter 也清帳");
}
{
    var l = new UnrestrictedPartyLedger();
    l.OnWrite(false, true, Me);
    l.OnWrite(false, true, Me); // 暫緩中被別人改回關，下一輪又寫：以現值為新原值
    Check(l.Settle(true, Me, out bool orig) == D.Restore && orig == false, "帳上有值但欄位被改過 → 以現值為原值");
}
{
    var l = new UnrestrictedPartyLedger();
    l.OnWrite(true, false, Alt);
    l.OnWrite(false, true, Me);
    Check(l.Settle(true, Me, out bool orig) == D.Restore && orig == false, "帳是別的角色的 → 以本角色現值為原值");
}
{
    var l = new UnrestrictedPartyLedger();
    l.OnWrite(false, true, Me);
    l.Drop();
    Check(!l.HasPending && l.Settle(true, Me, out _) == D.Nothing, "Drop 後不還原");
}

Console.WriteLine($"UnrestrictedParty: {checks} checks passed");
