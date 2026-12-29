using System.Collections.Generic;
using System;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using ECommons;

namespace AutoDuty.Helpers
{
    internal static class SchedulerHelper
    {
        internal class Schedule
        {
            internal List<Action> Action { get; set; } = [() => { }];

            internal int TimeMS   { get; set; } = 0;
            internal int Interval { get; set; } 

            internal Func<bool>? Condition { get; set; } = null;

            internal bool RunOnce { get; set; } = true;
        }

        internal static Dictionary<string, Schedule> Schedules = [];

        internal static void ScheduleAction(string name, Action action, int timeMS, bool runOnce = true) => ScheduleAction(name, [action], null, timeMS, runOnce);

        internal static void ScheduleAction(string name, List<Action> action, int timeMS, bool runOnce = true) => ScheduleAction(name, action, null, timeMS, runOnce);

        internal static void ScheduleAction(string name, Action action, Func<bool> condition, bool runOnce = true) => ScheduleAction(name, [action], condition, 0, runOnce);

        internal static void ScheduleAction(string name, List<Action> action, Func<bool> condition, bool runOnce = true) => ScheduleAction(name, action, condition, 0, runOnce);

        private static void ScheduleAction(string name, List<Action> action, Func<bool>? condition, int timeMS, bool runOnce = true)
        {
            Svc.Log.Debug($"Scheduler Helper - {name} enqueued for scheduling");

            _schedulesToAdd.Enqueue((name, new Schedule { Action = action, Condition = condition, TimeMS = timeMS > 0 ? Environment.TickCount + timeMS : 0, Interval = timeMS, RunOnce = runOnce }));
        }

        private static readonly Queue<(string, Schedule)> _schedulesToAdd = [];


        internal static void DescheduleAction(string name) => _schedulesToRemove.Enqueue(name);

        private static readonly Queue<string> _schedulesToRemove = [];

        /// <summary>擲過例外的鍵：每個鍵只記一次 Warning，之後同鍵再擲只記 Debug。</summary>
        private static readonly HashSet<string> _reportedFailures = [];

        private static void ReportFailure(string key, string what, Exception ex)
        {
            if (_reportedFailures.Add(key))
                Svc.Log.Warning($"SchedulerHelper - 排程「{key}」的{what}擲出例外，照常移除或重排，其餘排程不受影響：{ex}");
            else
                Svc.Log.Debug($"SchedulerHelper - 排程「{key}」的{what}又擲出例外：{ex.GetType().Name}: {ex.Message}");
        }

        /// <remarks>契約：每筆動作與條件各自隔離；移除與新增兩個迴圈每幀一定跑完，否則新排的動作（例如收工的 SetStageStopped）永遠加不進來。</remarks>
        internal static void ScheduleInvoker(IFramework _)
        {
            foreach (var schedule in Schedules)
            {
                bool due;
                try
                {
                    due = schedule.Value.TimeMS != 0 ? Environment.TickCount >= schedule.Value.TimeMS : schedule.Value.Condition?.Invoke() ?? false;
                }
                catch (Exception ex)
                {
                    // 條件每幀都會再求值一次，留著＝每幀重擲。
                    ReportFailure(schedule.Key, "條件", ex);
                    _schedulesToRemove.Enqueue(schedule.Key);
                    continue;
                }

                if (due)
                {
                    Svc.Log.Debug($"SchedulerHelper - Executing action {schedule.Key}");
                    foreach (var action in schedule.Value.Action)
                    {
                        try
                        {
                            action.Invoke();
                        }
                        catch (Exception ex)
                        {
                            ReportFailure(schedule.Key, "動作", ex);
                        }
                    }
                    if (schedule.Value.RunOnce || schedule.Value.Condition != null)
                        _schedulesToRemove.Enqueue(schedule.Key);
                    else
                        schedule.Value.TimeMS = Environment.TickCount + schedule.Value.Interval;
                }
            }

            while (_schedulesToRemove.Count !=0)
            {
                var schedule = _schedulesToRemove.Dequeue();
                if (schedule.IsNullOrEmpty())
                    continue;
                Svc.Log.Debug($"SchedulerHelper - {schedule} Removed from Scheduler");
                Schedules.Remove(schedule);
            }

            while (_schedulesToAdd.Count != 0)
            {
                (string? name, Schedule? schedule) = _schedulesToAdd.Dequeue();
                if (name.IsNullOrEmpty())
                    continue;

                if (!Schedules.TryAdd(name, schedule))
                {
                    Svc.Log.Debug($"SchedulerHelper - {name} already exists in Scheduler, updating");
                    Schedules[name] = schedule;
                }
                else
                    Svc.Log.Debug($"SchedulerHelper - {name} Added to Scheduler");
            }
        }
    }
}
