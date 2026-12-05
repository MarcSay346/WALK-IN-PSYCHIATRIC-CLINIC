using System;
using System.Collections.Generic;
using System.Linq;
using ClinicApi.Data;
using ClinicApi.Endpoints;
using ClinicApi.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ClinicApi.Tests;

/// <summary>Final project smart feature: wait estimates learned from history + shorter-wait suggestion.</summary>
public class SmartWaitServiceTests : IDisposable
{
    private readonly TestDatabase _db = new();
    private readonly SmartWaitService _smart;
    private readonly int _nate, _cole, _valdez, _nateQueue, _coleQueue, _valdezQueue;
    private int _nextUser;

    // "now" for every test: Thu Nov 19, 2026 at noon clinic time
    private static readonly DateTime Now = ClinicTime.ToUtc(new DateTime(2026, 11, 19, 12, 0, 0));

    public SmartWaitServiceTests()
    {
        _smart = new SmartWaitService(new SqlSmartWaitRepository(_db), () => Now);
        _nate = _db.AddService("Dr. Nate", durationMinutes: 60);
        _cole = _db.AddService("Dr. Cole", durationMinutes: 30);
        _valdez = _db.AddService("Dr. Valdez", durationMinutes: 45);
        _nateQueue = _db.AddQueue(_nate);
        _coleQueue = _db.AddQueue(_cole);
        _valdezQueue = _db.AddQueue(_valdez);
    }

    public void Dispose() => _db.Dispose();

    private int NewUser() => _db.AddUser($"user{++_nextUser}@test.com");

    /// <summary>Serves <paramref name="count"/> patients <paramref name="gapMinutes"/> apart, starting at 9 AM on a clinic day.</summary>
    private void ServeHistory(int queueId, int count, double gapMinutes, DateTime localDay)
    {
        var first = ClinicTime.ToUtc(localDay.Date.AddHours(9));
        for (var i = 0; i < count; i++)
        {
            var served = first.AddMinutes(gapMinutes * i);
            _db.AddEntry(queueId, NewUser(), served.AddMinutes(-20), "Served", served);
        }
    }

    private void AddWaiting(int queueId, int count)
    {
        for (var i = 0; i < count; i++)
            _db.AddEntry(queueId, NewUser(), Now.AddMinutes(-30 + i), "Waiting", position: i + 1);
    }

    private static List<DateTime> Times(params double[] minutesAfter9) =>
        minutesAfter9.Select(m => ClinicTime.ToUtc(new DateTime(2026, 11, 18, 9, 0, 0)).AddMinutes(m)).ToList();

    // ---------- the learning rule ----------

    [Fact]
    public void Pace_NotEnoughHistory_UsesExpectedDuration()
    {
        var pace = SmartWaitService.MinutesPerPatient(Times(0, 40, 80, 120), 60);   // only 3 gaps

        Assert.Equal(new PaceEstimate(60, "default", 3), pace);
    }

    [Fact]
    public void Pace_NoHistory_UsesExpectedDuration()
    {
        Assert.Equal(new PaceEstimate(30, "default", 0), SmartWaitService.MinutesPerPatient(new List<DateTime>(), 30));
    }

    [Fact]
    public void Pace_EnoughHistory_AveragesTheRealGaps()
    {
        var pace = SmartWaitService.MinutesPerPatient(Times(0, 40, 90, 130, 175, 215), 60);   // gaps 40,50,40,45,40

        Assert.Equal(new PaceEstimate(43, "history", 5), pace);
    }

    [Fact]
    public void Pace_IgnoresBreaks_DoubleClicks_AndOrderOfInput()
    {
        // gaps: 40, 0.5 (double click), 40, 300 (lunch, > 3 x 60), 40, 40, 40
        var times = Times(0, 40, 40.5, 80.5, 380.5, 420.5, 460.5, 500.5);
        times.Reverse();

        var pace = SmartWaitService.MinutesPerPatient(times, 60);

        Assert.Equal(new PaceEstimate(40, "history", 5), pace);
    }

    [Fact]
    public void Pace_DoesNotCountGapsBetweenDifferentDays()
    {
        var day1 = Times(0, 30, 60, 90);
        var day2 = day1.Select(t => t.AddDays(1)).ToList();   // 3 gaps each day; overnight gap ignored

        var pace = SmartWaitService.MinutesPerPatient(day1.Concat(day2), 60);

        Assert.Equal(new PaceEstimate(30, "history", 6), pace);
    }

    // ---------- estimates ----------

    [Fact]
    public void Estimate_WithHistory_UsesTheLearnedPace()
    {
        ServeHistory(_nateQueue, 7, 40, new DateTime(2026, 11, 18));   // 6 gaps of 40 min

        var estimate = _smart.Estimate("Dr. Nate", 3);

        Assert.Equal(80, estimate.EstimatedMinutes);   // 2 people ahead x 40
        Assert.Equal(40, estimate.MinutesPerPatient);
        Assert.Equal(60, estimate.DefaultMinutes);
        Assert.Equal("history", estimate.Basis);
        Assert.Equal(6, estimate.SampleSize);
    }

    [Fact]
    public void Estimate_WithoutHistory_UsesTheServiceDuration()
    {
        var estimate = _smart.Estimate("dr. nate", 3);

        Assert.Equal("Dr. Nate", estimate.Service);
        Assert.Equal(120, estimate.EstimatedMinutes);
        Assert.Equal("default", estimate.Basis);
    }

    [Fact]
    public void Estimate_IgnoresHistoryOlderThan30Days()
    {
        ServeHistory(_nateQueue, 7, 40, new DateTime(2026, 10, 1));

        Assert.Equal("default", _smart.Estimate("Dr. Nate", 2).Basis);
    }

    [Fact]
    public void Estimate_WithoutPosition_IsForSomeoneJoiningNow()
    {
        AddWaiting(_coleQueue, 2);

        var estimate = _smart.Estimate("Dr. Cole", null);

        Assert.Equal(3, estimate.Position);
        Assert.Equal(2, estimate.WaitingNow);
        Assert.Equal(60, estimate.EstimatedMinutes);
    }

    [Fact]
    public void Estimate_FirstInLine_IsZero()
    {
        Assert.Equal(0, _smart.Estimate("Dr. Nate", 1).EstimatedMinutes);
    }

    // ---------- shorter-wait suggestion ----------

    [Fact]
    public void Suggestion_PointsToTheFastestOpenService()
    {
        AddWaiting(_nateQueue, 3);     // joining now: 3 x 60 = 180 min
        AddWaiting(_valdezQueue, 2);   // 2 x 45 = 90 min
        AddWaiting(_coleQueue, 1);     // 1 x 30 = 30 min

        var suggestion = _smart.Estimate("Dr. Nate", null).Suggestion;

        Assert.Equal(new ServiceSuggestion("Dr. Cole", 30, 150), suggestion);
    }

    [Fact]
    public void Suggestion_UsesLearnedPaceOfTheOtherService()
    {
        AddWaiting(_nateQueue, 2);                                       // 2 x 60 = 120
        AddWaiting(_coleQueue, 2);
        ServeHistory(_coleQueue, 6, 70, new DateTime(2026, 11, 18));    // Cole really takes 70 -> 140
        _db.Scalar<int>("UPDATE Queue SET Status = 'Closed' WHERE QueueId = @id", new { id = _valdezQueue });

        Assert.Null(_smart.Estimate("Dr. Nate", null).Suggestion);
    }

    [Fact]
    public void Suggestion_NeverPointsToAClosedQueue()
    {
        AddWaiting(_nateQueue, 3);
        _db.Scalar<int>("UPDATE Queue SET Status = 'Closed' WHERE QueueId IN (@a, @b)", new { a = _coleQueue, b = _valdezQueue });

        Assert.Null(_smart.Estimate("Dr. Nate", null).Suggestion);
    }

    [Fact]
    public void Suggestion_ServiceWithNoQueueYet_CountsAsOpen()
    {
        _db.AddService("Dr. Kim", durationMinutes: 20);
        AddWaiting(_coleQueue, 2);                    // joining Cole now: 60 min
        AddWaiting(_valdezQueue, 2);                  // 90
        AddWaiting(_nateQueue, 2);                    // 120

        var suggestion = _smart.Estimate("Dr. Cole", null).Suggestion;

        Assert.Equal("Dr. Kim", suggestion!.Service);
        Assert.Equal(0, suggestion.EstimatedMinutes);
    }

    [Fact]
    public void Suggestion_SmallSavings_AreNotWorthSwitching()
    {
        AddWaiting(_coleQueue, 1);     // joining now: 30 min
        AddWaiting(_valdezQueue, 1);   // 45
        AddWaiting(_nateQueue, 1);     // 60
        _db.AddService("Dr. Kim", durationMinutes: 25);
        var kim = _db.Scalar<int>("SELECT ServiceId FROM Service WHERE Name = 'Dr. Kim'");
        AddWaiting(_db.AddQueue(kim), 1);        // 25 -> saves only 5

        Assert.Null(_smart.Estimate("Dr. Cole", null).Suggestion);
    }

    // ---------- validation ----------

    [Theory]
    [InlineData(null, null, "service")]
    [InlineData("  ", 2, "service")]
    [InlineData("Dr. Nate", 0, "position")]
    [InlineData("Dr. Nate", 1001, "position")]
    public void Estimate_BadInput_ReportsTheField(string? service, int? position, string field)
    {
        var ex = Assert.Throws<ApiValidationException>(() => _smart.Estimate(service, position));

        Assert.True(ex.Errors.ContainsKey(field));
    }

    [Fact]
    public void Estimate_UnknownService_IsNotFound()
    {
        Assert.Throws<KeyNotFoundException>(() => _smart.Estimate("Dr. Nobody", 1));
    }

    [Fact]
    public void NoDatabase_IsUnavailable()
    {
        var smart = new SmartWaitService(null);

        Assert.False(smart.Available);
        Assert.Throws<InvalidOperationException>(() => smart.Estimate("Dr. Nate", 1));
    }

    // ---------- endpoint ----------

    private static int StatusOf(IResult result) => ((IStatusCodeHttpResult)result).StatusCode ?? 0;

    [Fact]
    public void Endpoint_ReturnsTheEstimate()
    {
        var result = WaitTimeEndpoints.GetSmartEstimate("Dr. Nate", 2, _smart);

        Assert.Equal(200, StatusOf(result));
        var body = Assert.IsType<SmartWaitEstimate>(((IValueHttpResult)result).Value);
        Assert.Equal(60, body.EstimatedMinutes);
    }

    [Fact]
    public void Endpoint_BadInput_400_Unknown_404_NoDatabase_503()
    {
        Assert.Equal(400, StatusOf(WaitTimeEndpoints.GetSmartEstimate("Dr. Nate", -1, _smart)));
        Assert.Equal(404, StatusOf(WaitTimeEndpoints.GetSmartEstimate("Dr. Nobody", null, _smart)));
        Assert.Equal(503, StatusOf(WaitTimeEndpoints.GetSmartEstimate("Dr. Nate", 1, new SmartWaitService(null))));
    }

    [Fact]
    public void Registration_PicksInMemoryWithoutADatabase()
    {
        var services = new ServiceCollection();
        services.AddWaitTime();
        services.AddReports();
        using var provider = services.BuildServiceProvider();

        Assert.False(provider.GetRequiredService<SmartWaitService>().Available);
        Assert.False(provider.GetRequiredService<ReportService>().Available);
    }
}
