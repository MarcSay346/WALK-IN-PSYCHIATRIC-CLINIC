using System;
using System.Collections.Generic;
using System.Linq;
using Dapper;

namespace ClinicApi.Data;

/// <summary>A service, whether its queue is open, and how many people are waiting right now.</summary>
public class QueueSnapshot
{
    public int ServiceId { get; set; }
    public string Name { get; set; } = "";
    public int DurationMinutes { get; set; }
    public string? QueueStatus { get; set; }   // null = no queue yet (opens on the first join)
    public int Waiting { get; set; }
}

/// <summary>Data the smart wait-time feature needs.</summary>
public interface ISmartWaitRepository
{
    List<QueueSnapshot> GetQueues();

    /// <summary>When each patient of a service was served (QueueEntry.EndedAt), since a UTC time. Oldest first.</summary>
    List<DateTime> GetServedTimes(int serviceId, DateTime sinceUtc);
}

public class SqlSmartWaitRepository : ISmartWaitRepository
{
    private readonly IDbConnectionFactory _factory;

    public SqlSmartWaitRepository(IDbConnectionFactory factory) => _factory = factory;

    public List<QueueSnapshot> GetQueues()
    {
        using var db = _factory.Open();
        return db.Query<QueueSnapshot>(
            @"SELECT s.ServiceId, s.Name, s.DurationMinutes,
                     (SELECT q.Status FROM Queue q WHERE q.QueueId =
                         (SELECT MAX(q2.QueueId) FROM Queue q2 WHERE q2.ServiceId = s.ServiceId)) AS QueueStatus,
                     (SELECT COUNT(*) FROM QueueEntry e JOIN Queue q3 ON q3.QueueId = e.QueueId
                      WHERE q3.ServiceId = s.ServiceId AND e.Status = 'Waiting') AS Waiting
              FROM Service s
              ORDER BY s.Name").ToList();
    }

    public List<DateTime> GetServedTimes(int serviceId, DateTime sinceUtc)
    {
        using var db = _factory.Open();
        return db.Query<DateTime>(
            @"SELECT e.EndedAt FROM QueueEntry e
              JOIN Queue q ON q.QueueId = e.QueueId
              WHERE q.ServiceId = @serviceId AND e.Status = 'Served'
                AND e.EndedAt IS NOT NULL AND e.EndedAt >= @sinceUtc
              ORDER BY e.EndedAt",
            new { serviceId, sinceUtc }).ToList();
    }
}
