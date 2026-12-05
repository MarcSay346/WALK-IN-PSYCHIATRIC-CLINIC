using System;
using System.Collections.Generic;
using System.Linq;
using ClinicApi.Data;

namespace ClinicApi.Services;

/// <summary>How many minutes one patient really takes, and what that number is based on.</summary>
public record PaceEstimate(int MinutesPerPatient, string Basis, int SampleSize);

public record ServiceSuggestion(string Service, int EstimatedMinutes, int SavesMinutes);

public record SmartWaitEstimate(
    string Service,
    int Position,
    int EstimatedMinutes,
    int MinutesPerPatient,
    int DefaultMinutes,
    string Basis,          // "history" = learned from recent visits, "default" = the service's expected duration
    int SampleSize,
    int WaitingNow,
    ServiceSuggestion? Suggestion);

/// <summary>
/// Smart feature (Final Project): wait-time estimates that learn from the clinic's real history,
/// plus a suggestion when another provider would see the patient sooner.
///
/// Why it's "smart":
///   The old estimate was (people ahead) x (the service's expected duration), a fixed guess.
///   Every time an admin clicks "Serve Next", QueueEntry.EndedAt is saved. The time between two
///   serves of the same service on the same day is how long one patient really took. Averaging
///   those gaps over the last 30 days gives the real pace of each provider, which updates itself
///   as the clinic keeps working. With too little history it falls back to the expected duration.
/// </summary>
public class SmartWaitService
{
    public const int HistoryDays = 30;
    public const int MinSamples = 5;
    public const int MinSavingsMinutes = 10;
    public const int MaxPosition = 1000;

    private readonly ISmartWaitRepository? _repo;
    private readonly Func<DateTime> _utcNow;

    public SmartWaitService(ISmartWaitRepository? repo, Func<DateTime>? utcNow = null)
    {
        _repo = repo;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public bool Available => _repo is not null;

    private ISmartWaitRepository Repo =>
        _repo ?? throw new InvalidOperationException("The smart wait estimate needs the database.");

    // ---------- the learning rule (pure, easy to unit test) ----------

    /// <summary>
    /// Real minutes per patient from serve times. Only gaps between serves on the same clinic day count,
    /// and gaps under 1 minute (double clicks) or over 3x the expected duration (breaks, closed queue) are ignored.
    /// Needs at least <see cref="MinSamples"/> gaps, otherwise uses the expected duration.
    /// </summary>
    public static PaceEstimate MinutesPerPatient(IEnumerable<DateTime> servedTimesUtc, int defaultMinutes)
    {
        var maxGap = defaultMinutes * 3.0;
        var gaps = new List<double>();

        foreach (var day in servedTimesUtc.Select(ClinicTime.ToLocal).OrderBy(t => t).GroupBy(t => t.Date))
        {
            var times = day.ToList();
            for (var i = 1; i < times.Count; i++)
            {
                var gap = (times[i] - times[i - 1]).TotalMinutes;
                if (gap >= 1 && gap <= maxGap) gaps.Add(gap);
            }
        }

        if (gaps.Count < MinSamples)
            return new PaceEstimate(defaultMinutes, "default", gaps.Count);

        return new PaceEstimate(Math.Max(1, (int)Math.Round(gaps.Average())), "history", gaps.Count);
    }

    // ---------- estimate + suggestion ----------

    /// <summary>
    /// Wait estimate for a service. position = the patient's place in line;
    /// leave it null to estimate for someone joining now (at the back of the line).
    /// </summary>
    public SmartWaitEstimate Estimate(string? serviceName, int? position)
    {
        var errors = new Dictionary<string, string>();
        InputRules.RequiredText(errors, "service", "Service", serviceName, 100);
        if (position is not null)
            InputRules.IntInRange(errors, "position", "Queue position", position, 1, MaxPosition);
        InputRules.ThrowIfInvalid(errors);

        var queues = Repo.GetQueues();
        var target = queues.FirstOrDefault(q => q.Name.Equals(serviceName!.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"There is no service named '{serviceName!.Trim()}'.");

        var since = _utcNow().AddDays(-HistoryDays);
        var paces = new Dictionary<int, PaceEstimate>();
        PaceEstimate PaceOf(QueueSnapshot q) =>
            paces.TryGetValue(q.ServiceId, out var p)
                ? p
                : paces[q.ServiceId] = MinutesPerPatient(Repo.GetServedTimes(q.ServiceId, since), q.DurationMinutes);

        var pace = PaceOf(target);
        var place = position ?? target.Waiting + 1;
        var minutes = (place - 1) * pace.MinutesPerPatient;

        // compare with every other open queue, as if the patient joined at the back of it
        ServiceSuggestion? suggestion = null;
        foreach (var other in queues.Where(q => q.ServiceId != target.ServiceId && IsOpen(q)))
        {
            var otherMinutes = other.Waiting * PaceOf(other).MinutesPerPatient;
            var saves = minutes - otherMinutes;
            if (saves >= MinSavingsMinutes && (suggestion is null || otherMinutes < suggestion.EstimatedMinutes))
                suggestion = new ServiceSuggestion(other.Name, otherMinutes, saves);
        }

        return new SmartWaitEstimate(target.Name, place, minutes, pace.MinutesPerPatient, target.DurationMinutes,
            pace.Basis, pace.SampleSize, target.Waiting, suggestion);
    }

    private static bool IsOpen(QueueSnapshot q) =>
        q.QueueStatus is null || q.QueueStatus.Equals("Open", StringComparison.OrdinalIgnoreCase);
}
