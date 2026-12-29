namespace AutoDuty.Multibox;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows;
using ECommons;
using ECommons.Automation;
using ECommons.DalamudServices;
using ECommons.LanguageHelpers;
using ECommons.PartyFunctions;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Helpers;
using Lumina.Excel.Sheets;

/// <summary>
/// 多開協調(Multibox)。移植自上游 erdelf/AutoDuty 的 AutoDuty/Multibox/MultiboxUtility.cs。
/// </summary>
/// <remarks>
/// 🔴 紅線:一律手動觸發、預設關、沒有任何自動啟動點。<see cref="MultiboxConfiguration.MultiBox"/> 標了 [JsonIgnore] ⇒
/// **永遠不會寫進設定檔**,每次載入外掛都是關的;唯一的開關是 ConfigTab 裡使用者自己按的核取方塊。
/// <para>
/// 📌 與上游的差異(本 fork 結構較舊,不是照抄):成員走 Plugin 這個靜態單例(Indexer/Action);
/// 路徑序列化用 BuildTab.jsonSerializerOptions(PathAction 掛的是 System.Text.Json 的 [JsonPropertyName],用 Newtonsoft 欄名對不上會靜默序列化成空物件);
/// InfoProxyPartyInvite.Instance() 一律判空後才解參考;World 查表用 TryGetRow(WorldId 來自連線對端,是不可信輸入);
/// 本 pin 的 CStringPointer 沒有 string 的隱式轉換,InviteToParty 的名字自行 marshal 成 byte*。
/// </para>
/// <para>
/// 🔴 上游 Stage 列舉有 Idle = 11,本 fork 沒有:上游的 `Stage = Idle; Stage = Reading_Path;` 等價於直接設 Reading_Path。
/// **不可以拿 Stage.Stopped 代替 Idle** —— 本 fork 的 setter 對 Stopped 會呼叫 StopAndResetALL(),那會直接把整趟跑停掉。
/// </para>
/// </remarks>
public static class MultiboxUtility
{
    public class MultiboxConfiguration
    {
        // 🔴 [JsonIgnore]:多開開關是「執行期狀態」不是「設定」,絕不落地。
        // 這正是「預設關且無自動啟動點」的保證 —— 外掛每次載入都是 false。
        private bool multiBox = false;

        [Newtonsoft.Json.JsonIgnore]
        public bool MultiBox
        {
            get => this.multiBox;
            set
            {
                if (this.multiBox == value)
                    return;
                this.multiBox = value;

                Set(this.multiBox);
            }
        }

        /// <summary>卸載用:只把開關歸零,不走 <see cref="Set"/>(主機端停止會送 <c>/partycmd breakup</c>)。</summary>
        internal void ClearForUnload() => this.multiBox = false;

        public bool          SynchronizePath { get; set; } = true;
        public bool          Host            { get; set; } = false;
        public string        PipeName        { get; set; } = "AutoDutyPipe";
        public string        ServerName      { get; set; } = ".";
        public TransportType TransportType   { get; set; } = TransportType.NamedPipe;
        public string        ServerAddress   { get; set; } = "127.0.0.1";
        public int           ServerPort      { get; set; } = 1716;
    }

    public static MultiboxConfiguration Config => ConfigurationMain.Instance.multibox;

    private const string SERVER_AUTH_KEY = "AD_Server_Auth!";
    private const string CLIENT_AUTH_KEY = "AD_Client_Auth!";
    private const string CLIENT_CID_KEY  = "CLIENT_CID";
    private const string PARTY_INVITE    = "PARTY_INVITE";

    private const string KEEPALIVE_KEY          = "KEEP_ALIVE";
    private const string KEEPALIVE_RESPONSE_KEY = "KEEP_ALIVE received";

    private const string DUTY_QUEUE_KEY = "DUTY_QUEUE";
    private const string DUTY_EXIT_KEY  = "DUTY_EXIT";

    private const string DEATH_KEY       = "DEATH";
    private const string UNDEATH_KEY     = "UNDEATH";
    private const string DEATH_RESET_KEY = "DEATH_RESET";

    private const string PATH_STEPS = "PATH_STEPS";

    private const string STEP_COMPLETED = "STEP_COMPLETED";
    private const string STEP_START     = "STEP_START";

    internal static bool stepBlock = false;

    public static bool MultiboxBlockingNextStep
    {
        get
        {
            if (!Config.MultiBox)
                return false;

            return stepBlock;
        }
        set
        {
            DebugLog($"blocking step: {stepBlock} to {value}");
            if (!Config.MultiBox)
                return;

            if (!value)
                if (Config.Host)
                    Server.SendStepStart();

            if (stepBlock == value)
                return;

            stepBlock = value;

            if (stepBlock)
                if (Config.Host)
                {
                    Plugin.Action = "Waiting for clients";
                    Server.CheckStepProgress();
                }
                else
                {
                    Client.SendStepCompleted();
                }
        }
    }

    public static void IsDead(bool dead)
    {
        // 🔴 與上游不同:上游這裡寫的是 `if (Config.MultiBox) return;`,那會讓死亡同步在
        // 多開「開啟」時整個失效(明顯是筆誤,判斷方向反了)。這裡改成未開啟才 return。
        if (!Config.MultiBox)
            return;

        if (!Config.Host)
            Client.SendDeath(dead);
        else
            Server.CheckDeaths();
    }

    public static void Set(bool on)
    {
        if (on)
            ConfigurationMain.Instance.GetCurrentConfig.DutyModeEnum = DutyMode.Regular;

        if (Config.Host)
            Server.Set(on);
        else
            Client.Set(on);
    }

    /// <summary>
    /// 插件卸載時收掉多開:停監聽、取消連線迴圈(取消會關掉 socket／管道,解開卡在同步讀取上的迴圈),
    /// 最多等 <paramref name="timeoutMs"/> 毫秒,逾時記一次 Warning 放手。不擲例外。
    /// </summary>
    /// <remarks>刻意不走 <c>Set(false)</c>:主機端的停止會解散小隊,卸載／熱重載不該動到使用者的小隊。</remarks>
    internal static void Shutdown(int timeoutMs)
    {
        try
        {
            List<Task> pending = [];
            try
            {
                Config.ClearForUnload();
            }
            catch (Exception ex)
            {
                ErrorLog($"Shutdown: clearing MultiBox flag failed: {ex.Message}");
            }

            bool hadServer = Server.Shutdown(pending);
            bool hadClient = Client.Shutdown(pending);
            if (!hadServer && !hadClient)
                return;

            bool finished;
            try
            {
                finished = Task.WhenAll(pending).Wait(timeoutMs);
            }
            catch (AggregateException)
            {
                finished = true; // 取消／失敗也是已結束
            }

            int stillRunning = pending.Count(t => !t.IsCompleted);
            if (finished)
                Svc.Log.Information($"[Multibox] 卸載:已停止{(hadServer ? "主機端監聽" : "")}{(hadServer && hadClient ? "與" : "")}{(hadClient ? "用戶端連線" : "")},{pending.Count} 條連線迴圈都已結束。");
            else
                Svc.Log.Warning($"[Multibox] 卸載:{stillRunning}/{pending.Count} 條連線迴圈在 {timeoutMs} 毫秒內沒有結束,不再等待(socket／管道已關閉)。");
        }
        catch (Exception ex)
        {
            ErrorLog($"Shutdown error: {ex}");
        }
    }

    internal static class Server
    {
        public const             int             MAX_SERVERS   = 3;
        private static readonly  StreamString?[] streams       = new StreamString?[MAX_SERVERS];
        internal static readonly ClientInfo?[]   clients       = new ClientInfo?[MAX_SERVERS];
        private static readonly  Queue<string>[] messageQueues = [new(), new(), new()];

        internal static readonly DateTime[] keepAlives    = new DateTime[MAX_SERVERS];
        internal static readonly bool[]     stepConfirms  = new bool[MAX_SERVERS];
        private static readonly  bool[]     deathConfirms = new bool[MAX_SERVERS];

        private static ITransport?              transport;
        private static CancellationTokenSource? serverCts;
        private static Task?                    acceptTask;

        // 連線迴圈(執行緒池)寫、卸載時框架執行緒讀,一律 Volatile。
        private static readonly Task?[] handlerTasks = new Task?[MAX_SERVERS];

        /// <summary>伺服器是否真的起來了(供 UI 顯示,不參與任何決策)。</summary>
        internal static bool Running => transport != null;

        /// <summary>目前已認證連上的用戶端數量(供 UI 顯示)。</summary>
        internal static int ConnectedCount => clients.Count(c => c != null);

        public static void Set(bool on)
        {
            try
            {
                if (on)
                    StartServer();
                else
                    StopServer();
            }
            catch (Exception ex)
            {
                ErrorLog(ex.ToString());
            }
        }

        private static void StartServer()
        {
            try
            {
                if (transport != null) return;

                ITransport created = Config.TransportType switch
                {
                    TransportType.NamedPipe => new NamedPipeTransport(Config.PipeName),
                    TransportType.Tcp       => TcpTransport.ForServer(Config.ServerAddress, Config.ServerPort),
                    _                       => throw new NotImplementedException(Config.TransportType.ToString()),
                };

                // 綁定成功才指派:transport 非 null 就是 UI 的「主機已啟動」,失敗時留著會畫成綠色卻沒在監聽。
                try
                {
                    created.StartServer(MAX_SERVERS);
                }
                catch (Exception ex)
                {
                    try
                    {
                        created.Dispose();
                    }
                    catch (Exception disposeEx)
                    {
                        DebugLog($"Dispose after failed StartServer: {disposeEx.Message}");
                    }

                    ReportStartFailure(created, ex);
                    return;
                }

                transport = created;
                serverCts = new CancellationTokenSource();
                acceptTask = Task.Run(() => AcceptLoop(serverCts.Token), serverCts.Token);
                Svc.Log.Information($"[Multibox] 主機端已啟動,傳輸方式 {Config.TransportType}{(transport is TcpTransport tcp ? $",監聽 {tcp.Endpoint}" : "")}");
            }
            catch (Exception ex)
            {
                ErrorLog($"StartServer error: {ex}");
            }
        }

        private static void ReportStartFailure(ITransport failed, Exception ex)
        {
            string                          where = failed is TcpTransport tcp ? tcp.Endpoint : $"pipe \"{Config.PipeName}\"";
            System.Net.Sockets.SocketError? code  = (ex as System.Net.Sockets.SocketException)?.SocketErrorCode;
            ErrorLog($"StartServer failed on {where} (SocketError={code?.ToString() ?? "n/a"}): {ex}");

            string hint = code switch
            {
                System.Net.Sockets.SocketError.AddressNotAvailable => "Multibox host could not start: ?? is not an address of this computer. Turn Multibox off and set the server address to 127.0.0.1 or this computer's LAN address.".Loc(where),
                System.Net.Sockets.SocketError.AddressAlreadyInUse => "Multibox host could not start: ?? is already in use by another program. Turn Multibox off and pick a different port.".Loc(where),
                _                                                  => "Multibox host could not start on ??. Turn Multibox off, check the connection settings and try again; details are in the log.".Loc(where),
            };
            Svc.Chat.PrintError(hint, "AutoDuty");
        }

        private static void StopServer()
        {
            try
            {
                serverCts?.Cancel();
                transport?.StopServer();
                transport?.Dispose();
                transport = null;
                serverCts = null;

                for (int i = 0; i < MAX_SERVERS; i++)
                {
                    streams[i] = null;
                    clients[i] = null;
                    messageQueues[i].Clear();
                    keepAlives[i]   = DateTime.MinValue;
                    stepConfirms[i] = false;
                }

                if (Plugin is { InDungeon: false })
                {
                    Chat.ExecuteCommand("/partycmd breakup");

                    SchedulerHelper.ScheduleAction("MultiboxServer PartyBreakup Accept", () =>
                                                                                         {
                                                                                             unsafe
                                                                                             {
                                                                                                 InfoProxyPartyInvite* invite = InfoProxyPartyInvite.Instance();
                                                                                                 if (invite == null)
                                                                                                 {
                                                                                                     SchedulerHelper.DescheduleAction("MultiboxServer PartyBreakup Accept");
                                                                                                     return;
                                                                                                 }

                                                                                                 Utf8String inviterName = invite->InviterName;

                                                                                                 if (UniversalParty.Length <= 1)
                                                                                                 {
                                                                                                     SchedulerHelper.DescheduleAction("MultiboxServer PartyBreakup Accept");
                                                                                                     return;
                                                                                                 }

                                                                                                 if (GenericHelpers.TryGetAddonByName("SelectYesno", out AtkUnitBase* addonSelectYesno) &&
                                                                                                     GenericHelpers.IsAddonReady(addonSelectYesno))
                                                                                                 {
                                                                                                     // 🔴 這是 500 毫秒重複排程,窗還在就會一直按。確認框「關閉中」的那幾幀
                                                                                                     //    TryGetAddonByName 與 IsAddonReady 三關全過,再按一次就是攔不到的存取違規
                                                                                                     //    (AddonMaster.Yes() 還會強制翻 NodeFlags 繞過遊戲自己的防重按)。
                                                                                                     //    順序:先看守衛擋不擋(擋著的那幾幀連文字都不讀)→ 讀提示文字 →
                                                                                                     //    讀到 U+FFFD 這一幀不碰 → 登記 → 按。
                                                                                                     if (!AddonPressGuard.IsHeld("SelectYesno", addonSelectYesno))
                                                                                                     {
                                                                                                         AddonMaster.SelectYesno yesno  = new(addonSelectYesno);
                                                                                                         string                 prompt = yesno.Text;
                                                                                                         if (!AddonPressGuard.IsTextCorrupt("SelectYesno", prompt)
                                                                                                             && AddonPressGuard.TryBeginPress("SelectYesno", addonSelectYesno))
                                                                                                         {
                                                                                                             if (prompt.Contains(inviterName.ToString()))
                                                                                                                 yesno.Yes();
                                                                                                             else
                                                                                                                 yesno.No();
                                                                                                         }
                                                                                                     }
                                                                                                 }

                                                                                                 if (GenericHelpers.TryGetAddonByName("Social", out AtkUnitBase* addonSocial) &&
                                                                                                     GenericHelpers.IsAddonReady(addonSocial))
                                                                                                 {
                                                                                                     ErrorLog("/partycmd breakup opened the party menu instead");
                                                                                                     SchedulerHelper.DescheduleAction("MultiboxServer PartyBreakup Accept");
                                                                                                     return;
                                                                                                 }
                                                                                             }
                                                                                         }, 500, false);
                }

                Svc.Log.Information("[Multibox] 主機端已停止");
            }
            catch (Exception ex)
            {
                ErrorLog($"StopServer error: {ex}");
            }
        }

        /// <summary>卸載用的 <see cref="StopServer"/>:不解散小隊,只取消、關監聽,把要等的迴圈放進 <paramref name="pending"/>。</summary>
        /// <returns>主機端原本有沒有在跑。</returns>
        internal static bool Shutdown(List<Task> pending)
        {
            CancellationTokenSource? cts = serverCts;
            ITransport?              t   = transport;
            if (cts == null && t == null)
                return false;

            // 先取消:接受到的連線都以這個 token 註冊了 Dispose,取消即關 socket／管道。
            try
            {
                cts?.Cancel();
            }
            catch (Exception ex)
            {
                ErrorLog($"Shutdown cancel error: {ex.Message}");
            }

            try
            {
                t?.StopServer();
                t?.Dispose();
            }
            catch (Exception ex)
            {
                ErrorLog($"Shutdown transport error: {ex.Message}");
            }

            transport = null;
            serverCts = null;

            if (acceptTask != null)
                pending.Add(acceptTask);
            acceptTask = null;
            for (int i = 0; i < MAX_SERVERS; i++)
            {
                Task? h = Volatile.Read(ref handlerTasks[i]);
                if (h != null)
                    pending.Add(h);
                Volatile.Write(ref handlerTasks[i], null);
            }

            return true;
        }

        // 本檔四支連線迴圈一律回 Task、不用 async void:它們都從 Task.Run 進來(沒有 SynchronizationContext),
        // async void 漏出去的例外是執行緒池上的未處理例外＝整個遊戲結束;回 Task 時最壞只是一個沒人觀察的失敗工作。
        private static async Task AcceptLoop(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    Stream s   = await transport!.AcceptConnectionAsync(ct);
                    int    idx = -1;
                    for (int i = 0; i < MAX_SERVERS; i++)
                    {
                        if (streams[i] == null)
                        {
                            idx = i;
                            break;
                        }
                    }

                    if (idx == -1)
                    {
                        try
                        {
                            await s.DisposeAsync();
                        }
                        catch (Exception ex)
                        {
                            ErrorLog(ex.ToString());
                        }

                        continue;
                    }

                    streams[idx] = new StreamString(s);

                    int capturedIdx = idx;
                    Volatile.Write(ref handlerTasks[capturedIdx], Task.Run(() => ConnectionHandler(s, capturedIdx, ct), ct));
                }
            }
            catch (OperationCanceledException)
            {
                DebugLog("AcceptLoop ended due to cancellation");
            }
            catch (Exception ex)
            {
                ErrorLog($"AcceptLoop error: {ex}");
            }
        }

        private static async Task ConnectionHandler(Stream stream, int index, CancellationToken ct)
        {
            try
            {
                await using Stream s = stream;
                if (streams[index] == null)
                    return;
                StreamString ss = streams[index]!;
                ss.WriteString(SERVER_AUTH_KEY);
                if (ss.ReadString() != CLIENT_AUTH_KEY)
                    return;

                Svc.Log.Information($"[Multibox] 用戶端 {index} 已通過認證");
                keepAlives[index] = DateTime.Now;
                Task sendTask = Task.Run(async () => await ServerSendThread(index, ct), ct);

                while (!ct.IsCancellationRequested && !sendTask.IsCompleted)
                {
                    await Task.Delay(100, ct);
                    string   message = ss.ReadString().Trim();
                    string[] split   = message.Split("|");

                    switch (split[0])
                    {
                        case "" when message.Length == 0:
                            DebugLog($"Client {index} closed the connection.");
                            return;
                        case CLIENT_CID_KEY:
                            // 對端送來的欄位是不可信輸入,格式不對就丟掉不要讓整條連線炸掉。
                            if (split.Length < 4                          ||
                                !ulong.TryParse(split[1], out ulong cid)  ||
                                !ushort.TryParse(split[3], out ushort wid))
                            {
                                ErrorLog($"Malformed {CLIENT_CID_KEY} from {index}: {message}");
                                break;
                            }

                            clients[index] = new ClientInfo(cid, split[2], wid);

                            // 🔴🔴 卸載期旁路(見 SkipDuringFrameworkUnload):無延遲的 RunOnTick 在 IsFrameworkUnloading 為真時會就地在呼叫端執行緒執行,
                            //    而 ConnectionHandler 從 Task.Run 進來 ⇒ 這裡一定是執行緒池的執行緒。
                            //    委派裡的 PartyHelper.IsPartyMember、Player.CurrentWorldId、InviteToParty(...) 全是原生記憶體存取。
                            //    🔑 跳過等同於「這次沒送出邀請」,對端本來就要能處理「邀請沒來」(它只是等不到 PARTY_INVITE)。
                            if (SkipDuringFrameworkUnload("送出組隊邀請"))
                                break;

                            _ = Svc.Framework.RunOnTick(() =>
                                                        {
                                                            unsafe
                                                            {
                                                                ClientInfo? client = clients[index];
                                                                if (client == null)
                                                                    return;

                                                                Svc.Log.Information($"[Multibox] 收到用戶端識別:{client.CID} {client.CName} {client.WorldId}");

                                                                if (!PartyHelper.IsPartyMember(client.CID))
                                                                {
                                                                    InfoProxyPartyInvite* invite = InfoProxyPartyInvite.Instance();
                                                                    if (invite == null)
                                                                    {
                                                                        ErrorLog("InfoProxyPartyInvite unavailable, skipping invite");
                                                                        return;
                                                                    }

                                                                    // 📌 本 pin 的 ECommons 是 Player.CurrentWorldId(uint),
                                                                    // 不是上游較新版的 Player.CurrentWorld.RowId。
                                                                    if (client.WorldId == Player.CurrentWorldId)
                                                                    {
                                                                        // 📌 本 pin 的 CStringPointer 沒有 string 的隱式轉換,
                                                                        // 必須自己 marshal 成 NUL 結尾的 byte*。
                                                                        byte[] nameBytes = Encoding.UTF8.GetBytes(client.CName + "\0");
                                                                        fixed (byte* pName = nameBytes)
                                                                            invite->InviteToParty(client.CID, pName, client.WorldId);
                                                                    }
                                                                    else
                                                                    {
                                                                        invite->InviteToPartyContentId(client.CID, 0);
                                                                    }

                                                                    ss.WriteString(PARTY_INVITE);
                                                                }

                                                                stepConfirms[index] = false;
                                                            }
                                                        }, cancellationToken: ct);
                            break;
                        case KEEPALIVE_KEY:
                            ss.WriteString(KEEPALIVE_RESPONSE_KEY);
                            break;
                        case KEEPALIVE_RESPONSE_KEY:
                            break;
                        // CheckStepProgress 讀 Plugin.Stage／Actions、寫 stepBlock；CheckDeaths 讀 Player.IsDead（原生）⇒ 排到框架執行緒。
                        case STEP_COMPLETED:
                            RunOnFramework(STEP_COMPLETED, () =>
                            {
                                stepConfirms[index] = true;
                                CheckStepProgress();
                            });
                            break;
                        case DEATH_KEY:
                            RunOnFramework(DEATH_KEY, () =>
                            {
                                deathConfirms[index] = true;
                                CheckDeaths();
                            });
                            break;
                        case UNDEATH_KEY:
                            RunOnFramework(UNDEATH_KEY, () => deathConfirms[index] = false);
                            break;
                        default:
                            ss.WriteString($"Unknown Message from {index}: {message}");
                            continue;
                    }

                    keepAlives[index] = DateTime.Now;
                }
            }
            catch (OperationCanceledException)
            {
                DebugLog($"Connection handler ended due to cancellation {index}");
            }
            catch (Exception e)
            {
                ErrorLog($"ConnectionHandler error {index}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                streams[index] = null;
                clients[index] = null;
            }
        }

        private static async Task ServerSendThread(int index, CancellationToken ct)
        {
            try
            {
                DebugLog("SEND Initialized with " + index);

                while (!ct.IsCancellationRequested && streams[index] != null)
                {
                    if (messageQueues[index].Count > 0)
                    {
                        string message = messageQueues[index].Dequeue();
                        streams[index]?.WriteString(message);
                    }
                    else if ((DateTime.Now - keepAlives[index]).TotalSeconds > 15)
                    {
                        // if no messages to send and the connection is stale, send a keepalive to check.
                        // (Usually this is the clients job but the tcp socket doesn't die immediately)
                        streams[index]?.WriteString(KEEPALIVE_KEY);
                        await Task.Delay(1000, ct);
                    }

                    await Task.Delay(100, ct);
                }
            }
            catch (OperationCanceledException)
            {
                DebugLog($"SendLoop ended due to cancellation for {index}");
            }
            catch (Exception e)
            {
                ErrorLog($"SERVER SEND ERROR for {index}: " + e);
            }
        }

        public static bool AllInParty()
        {
            for (int i = 0; i < MAX_SERVERS; i++)
            {
                if (clients[i] == null || !PartyHelper.IsPartyMember(clients[i]!.CID))
                    return false;
            }

            return true;
        }

        public static void CheckDeaths()
        {
            if (deathConfirms.All(x => x) && Player.IsDead)
            {
                for (int i = 0; i < deathConfirms.Length; i++)
                    deathConfirms[i] = false;

                DebugLog("All dead");
                SendToAllClients(DEATH_RESET_KEY);
            }
            else
            {
                DebugLog("Not all clients are dead yet, waiting for more death.");
            }
        }

        public static void CheckStepProgress()
        {
            if ((Plugin.Stage != Stage.Looping && Plugin.Indexer >= 0 && Plugin.Indexer < Plugin.Actions.Count && Plugin.Actions[Plugin.Indexer].Tag == ActionTag.Treasure || stepConfirms.All(x => x)) && stepBlock)
            {
                for (int i = 0; i < stepConfirms.Length; i++)
                    stepConfirms[i] = false;

                DebugLog("All clients completed the step");
                stepBlock = false;
            }
            else
            {
                DebugLog("Not all clients have completed the step yet, waiting for more confirmations.");
            }
        }

        public static void SendStepStart()
        {
            DebugLog("Synchronizing Clients to Server step");
            SendToAllClients($"{STEP_START}|{Plugin.Indexer}");
        }

        public static void ExitDuty()
        {
            DebugLog("exiting duty");
            SendToAllClients(DUTY_EXIT_KEY);
            for (int i = 0; i < stepConfirms.Length; i++)
                stepConfirms[i] = false;
        }

        public static void Queue()
        {
            DebugLog("Queue initiated");
            SendToAllClients(DUTY_QUEUE_KEY);
            for (int i = 0; i < stepConfirms.Length; i++)
                stepConfirms[i] = false;
            stepBlock = false;
        }

        // 📌 本 fork 的 PathAction 掛的是 System.Text.Json 的 [JsonPropertyName],
        // 用 Newtonsoft 序列化欄名會對不上 ⇒ 一律走 BuildTab.jsonSerializerOptions。
        public static void SendPath() =>
            SendToAllClients($"{PATH_STEPS}|{JsonSerializer.Serialize(Plugin.Actions, BuildTab.jsonSerializerOptions)}");

        private static void SendToAllClients(string message)
        {
            DebugLog("Enqueuing to send: " + message);
            foreach (Queue<string> queue in messageQueues)
                queue.Enqueue(message);
        }

        internal record ClientInfo(ulong CID, string CName, ushort WorldId)
        {
            private string? world;

            // 🔴 WorldId 來自連線對端(不可信),GetRow 查無此列會擲 ArgumentOutOfRangeException
            // ⇒ 一律 TryGetRow。
            public string World =>
                this.world ??= Svc.Data.Excel.GetSheet<World>().TryGetRow(this.WorldId, out World row)
                                   ? row.Name.GetText()
                                   : $"#{this.WorldId}";
        }
    }

    internal static class Client
    {
        private static StreamString?            clientSS;
        private static CancellationTokenSource? clientCts;
        private static Task?                    connectionTask;

        /// <summary>用戶端是否已建立串流(供 UI 顯示,不參與任何決策)。</summary>
        internal static bool Connected => clientSS != null;

        /// <summary>已按下開關但還沒連上(供 UI 區分「連線中」與「未啟用」)。</summary>
        internal static bool Connecting => clientCts != null && clientSS == null;

        public static void Set(bool on)
        {
            if (on)
            {
                clientCts      = new CancellationTokenSource();
                connectionTask = Task.Run(() => ClientConnectionThread(clientCts.Token), clientCts.Token);
            }
            else
            {
                try
                {
                    clientCts?.Cancel();
                }
                catch (Exception ex)
                {
                    ErrorLog(ex.ToString());
                }

                clientSS  = null;
                clientCts = null;
            }
        }

        /// <summary>卸載用:取消連線(連到主機的串流以這個 token 註冊了 Dispose),把連線迴圈放進 <paramref name="pending"/>。</summary>
        /// <returns>用戶端原本有沒有在跑。</returns>
        internal static bool Shutdown(List<Task> pending)
        {
            CancellationTokenSource? cts = clientCts;
            if (cts == null)
                return false;

            try
            {
                cts.Cancel();
            }
            catch (Exception ex)
            {
                ErrorLog($"Client shutdown cancel error: {ex.Message}");
            }

            clientCts = null;
            if (connectionTask != null)
                pending.Add(connectionTask);
            connectionTask = null;
            return true;
        }

        private static async Task ClientConnectionThread(CancellationToken ct)
        {
            try
            {
                using ITransport transport = Config.TransportType switch
                {
                    TransportType.NamedPipe => new NamedPipeTransport(Config.PipeName, Config.ServerName),
                    TransportType.Tcp       => new TcpTransport(Config.ServerAddress, Config.ServerPort),
                    _                       => throw new NotImplementedException(Config.TransportType.ToString()),
                };

                Svc.Log.Information($"[Multibox] 連線至主機端({Config.TransportType})...");
                await using Stream clientStream = await transport.ConnectToServerAsync(ct);

                clientSS = new StreamString(clientStream);

                if (clientSS.ReadString() == SERVER_AUTH_KEY)
                {
                    clientSS.WriteString(CLIENT_AUTH_KEY);

                    // 🔴🔴 卸載期旁路(見 SkipDuringFrameworkUnload):無延遲的 RunOnTick 在 IsFrameworkUnloading 為真時就地在呼叫端
                    //    執行緒執行。這一整支從 Task.Run 進來,await ConnectToServerAsync 之後跑在執行緒池的執行緒上
                    //    ⇒ 關遊戲那一瞬間委派會在那條執行緒上讀 Player.CID／Player.Name／Player.CurrentWorldId(原生記憶體存取)。
                    //    🔑 卸載期直接跳過:沒送出識別等同於「這次沒接上多開」,而多開本來就會在外掛卸載時整組收掉。
                    if (!SkipDuringFrameworkUnload("送出本機角色識別"))
                        _ = Svc.Framework.RunOnTick(() =>
                                                {
                                                    if (Player.CID != 0)
                                                        clientSS.WriteString($"{CLIENT_CID_KEY}|{Player.CID}|{Player.Name}|{Player.CurrentWorldId}");
                                                }, cancellationToken: ct);

                    _ = Task.Run(() => ClientKeepAliveThread(ct), ct);
                    while (!ct.IsCancellationRequested)
                    {
                        string   message = clientSS.ReadString().Trim();
                        string[] split   = message.Split("|");

                        switch (split[0])
                        {
                            case "" when message.Length == 0:
                                DebugLog("Server closed the connection.");
                                return;
                            case STEP_START:
                                if (split.Length > 1 && int.TryParse(split[1], out int step))
                                {
                                    RunOnFramework(STEP_START, () =>
                                    {
                                        Plugin.Indexer = step;
                                        stepBlock      = false;
                                        // 📌 上游這裡是 `Stage = Idle; Stage = Reading_Path;`。本 fork 沒有
                                        // Stage.Idle,而兩者在本 fork 的 setter 都不命中任何 case ⇒ 直接設
                                        // Reading_Path 等價。🔴 不可改用 Stage.Stopped(會 StopAndResetALL)。
                                        Plugin.Stage = Stage.Reading_Path;
                                    });
                                }

                                break;
                            case KEEPALIVE_KEY:
                                clientSS.WriteString(KEEPALIVE_RESPONSE_KEY);
                                break;
                            case KEEPALIVE_RESPONSE_KEY:
                                break;
                            case DUTY_QUEUE_KEY:
                                RunOnFramework(DUTY_QUEUE_KEY, QueueHelper.InvokeAcceptOnly);
                                break;
                            case DUTY_EXIT_KEY:
                                RunOnFramework(DUTY_EXIT_KEY, () =>
                                {
                                    stepBlock = false;
                                    ExitDutyHelper.Invoke();
                                });
                                break;
                            case PARTY_INVITE:
                                RunOnFramework(PARTY_INVITE, () => SchedulerHelper.ScheduleAction("MultiboxClient PartyInvite Accept", () =>
                                                                                                    {
                                                                                                        unsafe
                                                                                                        {
                                                                                                            if (UniversalParty.Length > 1)
                                                                                                            {
                                                                                                                PartyHelper.LeaveParty();
                                                                                                                return;
                                                                                                            }

                                                                                                            InfoProxyPartyInvite* invite = InfoProxyPartyInvite.Instance();
                                                                                                            if (invite == null)
                                                                                                                return;

                                                                                                            Utf8String inviterName = invite->InviterName;
                                                                                                            if (invite->InviterWorldId != 0                                                    &&
                                                                                                                UniversalParty.Length <= 1                                                     &&
                                                                                                                GenericHelpers.TryGetAddonByName("SelectYesno", out AtkUnitBase* addonSelectYesno) &&
                                                                                                                GenericHelpers.IsAddonReady(addonSelectYesno))
                                                                                                            {
                                                                                                                // 與主機端那一段相同：500 毫秒重複排程 + AddonMaster 會繞過遊戲的防重按,
                                                                                                                // 「關閉中」那幾幀的重按只有 AddonPressGuard 擋得住。
                                                                                                                // 順序:守衛擋著就連文字都不讀 → 讀提示 → U+FFFD 這一幀不碰 → 登記 → 按。
                                                                                                                if (AddonPressGuard.IsHeld("SelectYesno", addonSelectYesno))
                                                                                                                    return;

                                                                                                                AddonMaster.SelectYesno yesno  = new(addonSelectYesno);
                                                                                                                string                 prompt = yesno.Text;
                                                                                                                if (AddonPressGuard.IsTextCorrupt("SelectYesno", prompt)
                                                                                                                    || !AddonPressGuard.TryBeginPress("SelectYesno", addonSelectYesno))
                                                                                                                    return;

                                                                                                                if (prompt.Contains(inviterName.ToString()))
                                                                                                                {
                                                                                                                    yesno.Yes();
                                                                                                                    SchedulerHelper.DescheduleAction("MultiboxClient PartyInvite Accept");
                                                                                                                }
                                                                                                                else
                                                                                                                {
                                                                                                                    yesno.No();
                                                                                                                }
                                                                                                            }
                                                                                                        }
                                                                                                    }, 500, false));
                                break;
                            case PATH_STEPS:
                                List<PathAction>? steps = JsonSerializer.Deserialize<List<PathAction>>(message[(split[0].Length + 1)..], BuildTab.jsonSerializerOptions);
                                if (steps is { Count: > 0 })
                                {
                                    DebugLog("setting steps from host");
                                    RunOnFramework(PATH_STEPS, () => Plugin.Actions = steps);
                                }

                                break;
                            default:
                                ErrorLog("Unknown response: " + message);
                                break;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                DebugLog("ClientConnection ended due to cancellation");
            }
            catch (Exception e)
            {
                ErrorLog($"Client ERROR: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                // 這裡在上面兩個 catch 之外:setter 會一路走到 Set(false)(讀設定單例、收掉連線),擲出去就沒有人接。
                try
                {
                    Config.MultiBox = false;
                }
                catch (Exception e)
                {
                    ErrorLog($"Client cleanup error: {e}");
                }
            }
        }

        private static async Task ClientKeepAliveThread(CancellationToken ct)
        {
            try
            {
                await Task.Delay(1000, ct);
                while (!ct.IsCancellationRequested && clientSS != null)
                {
                    clientSS?.WriteString(KEEPALIVE_KEY);
                    await Task.Delay(10000, ct);
                }
            }
            catch (OperationCanceledException)
            {
                DebugLog("ClientKeepalive ended due to cancellation");
            }
            catch (Exception e)
            {
                ErrorLog("Client KEEPALIVE Error: " + e);
            }
        }

        public static void SendStepCompleted()
        {
            if (clientSS == null)
            {
                DebugLog("Client not connected, cannot send step completed.");
                return;
            }

            Plugin.Action = "Waiting for others";
            clientSS.WriteString(STEP_COMPLETED);
            DebugLog("Step completed sent to server.");
        }

        public static void SendDeath(bool dead)
        {
            if (clientSS == null)
            {
                DebugLog("Client not connected, cannot send death.");
                return;
            }

            clientSS.WriteString(dead ? DEATH_KEY : UNDEATH_KEY);
            DebugLog("Death sent to server.");
        }
    }

    /// <summary>連線迴圈跑在執行緒池：寫 <c>Plugin</c> 狀態、讀原生、按窗、呼叫別的插件一律經這裡排到框架執行緒。</summary>
    /// <remarks>與 IPC 端點共用 <see cref="FrameworkWorkQueue"/>，照收到的順序執行（PATH_STEPS 必須先於 STEP_START 生效）。</remarks>
    private static void RunOnFramework(string what, System.Action action) =>
        FrameworkWorkQueue.Run(what, action, LogDrainFailure);

    private static readonly System.Action<string, Exception> LogDrainFailure =
        (what, e) => ErrorLog($"{what} failed on the framework thread: {e}");

    /// <summary>同一則卸載期訊息每 10 秒重印一次;節流表上限 32 鍵,避免鍵意外發散時無限成長。</summary>
    private static readonly KeyedLogThrottle UnloadLog = new(10000, 32);

    /// <summary>
    /// 判斷「現在是不是 Dalamud 卸載期,而且我不在 framework 執行緒上」。
    /// 為真時呼叫端應該直接放棄這次要排給 framework 執行緒的工作。
    /// </summary>
    /// <remarks>
    /// 🔴 為什麼需要:<c>Svc.Framework.RunOnTick</c>(無 delay／delayTicks)與
    /// <c>RunOnFrameworkThread</c> 在 <c>IsFrameworkUnloading</c> 為真時<b>就地在呼叫端的
    /// 執行緒上執行</b>委派(本 pin <c>Dalamud/Game/Framework.cs</c>)——
    /// 「丟回 framework 執行緒再讀原生狀態」這層保護在關遊戲／停用外掛那一瞬間整個失效,
    /// 而 AccessViolationException 攔不到,使用者看到的是遊戲直接關掉。
    /// <para>
    /// 📌 <b>已經在 framework 執行緒上時一律回 false</b>(那本來就是安全的執行緒)。
    /// 🔴 節流刻意<b>不用</b> <c>EzThrottler</c>:那是整個外掛共用的靜態 <c>Dictionary</c> 且零同步,
    /// 而這條路徑跑在連線執行緒上;所以用自帶鎖的 <see cref="KeyedLogThrottle"/>。
    /// 📌 診斷寫 Information:這是要使用者回報的診斷。
    /// </para>
    /// </remarks>
    private static bool SkipDuringFrameworkUnload(string what)
    {
        if (!Svc.Framework.IsFrameworkUnloading || Svc.Framework.IsInFrameworkUpdateThread)
            return false;

        if (UnloadLog.ShouldLog(what))
            Svc.Log.Information($"[Multibox] Dalamud 正在卸載,已跳過「{what}」。卸載期的 RunOnTick 會就地在呼叫端的執行緒上執行,保護不了原生記憶體存取;此時多開功能失效可以接受,遊戲崩潰不行。");

        return true;
    }

    private static void DebugLog(string message) =>
        Svc.Log.Debug($"Pipe Connection: {message}");

    private static void ErrorLog(string message) =>
        Svc.Log.Error($"Pipe Connection: {message}");

    private class StreamString(Stream ioStream)
    {
        private readonly UnicodeEncoding streamEncoding = new();

        public string ReadString()
        {
            int b1 = ioStream.ReadByte();
            int b2 = ioStream.ReadByte();

            if (b1 == -1 || b2 == -1)
            {
                DebugLog("End of stream reached.");
                return string.Empty;
            }

            int    len      = b1 * 256 + b2;
            byte[] inBuffer = new byte[len];
            int    n        = 0;
            while (n < len)
            {
                int c = ioStream.Read(inBuffer, n, len - n);
                if (c == 0)
                {
                    ErrorLog("Stream closed unexpectedly");
                    return string.Empty;
                }

                n += c;
            }

            string readString = this.streamEncoding.GetString(inBuffer);

            DebugLog("Reading: " + readString);
            return readString;
        }

        public int WriteString(string outString)
        {
            DebugLog("Writing: " + outString);

            byte[] outBuffer = this.streamEncoding.GetBytes(outString);
            int    len       = outBuffer.Length;
            if (len > ushort.MaxValue)
                throw new ArgumentException("String too long to write to stream");
            ioStream.WriteByte((byte)(len / 256));
            ioStream.WriteByte((byte)(len & 255));
            ioStream.Write(outBuffer, 0, len);
            ioStream.Flush();

            return outBuffer.Length + 2;
        }
    }
}
