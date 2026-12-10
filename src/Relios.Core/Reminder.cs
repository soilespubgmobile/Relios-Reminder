using System.Globalization;

namespace Relios.Core;

// Numeric values 0-7 are preserved from the original schema.
public enum RepeatKind { Once, Minutes, Hours, Daily, Weekly, Monthly, Yearly, Weekdays, SelectedWeekdays, MonthEnd, MonthlyNthWeekday }
public enum ReminderState { Active, Paused, Completed }

public sealed record Reminder
{
    public long Id { get; init; }
    public string Title { get; init; } = "";
    public string Notes { get; init; } = "";
    public string Category { get; init; } = "Kişisel";
    public string Priority { get; init; } = "Normal";
    public DateTime Anchor { get; init; }
    public DateTime Due { get; init; }
    // Kept only to migrate a snooze from the original v1 database.
    public DateTimeOffset? SnoozeUntil { get; init; }
    public RepeatKind Repeat { get; init; }
    public int Interval { get; init; } = 1;
    public int WeekMask { get; init; } = 62; // Sun=1, Mon=2, ... Sat=64
    public DateTime? EndDate { get; init; }
    // Canonical, culture-independent dates. Equality remains stable for optimistic edits.
    public string Exceptions { get; init; } = "";
    public bool AfterCompletion { get; init; }
    public bool DayOnly { get; init; }
    public bool DayAlert { get; init; }
    public string LeadDays { get; init; } = "";
    public long? LinkedNote { get; init; }
    public bool Scheduled { get; init; } = true;
    public bool Sound { get; init; } = true;
    public bool Pinned { get; init; }
    public ReminderState State { get; init; } = ReminderState.Active;
    public bool Deleted { get; init; }
}

public sealed record PendingAlarm(long Id, long ReminderId, string Title, string Notes, string Category,
    string Priority, DateTime ScheduledWall, DateTimeOffset AvailableAt, bool Sound, bool Snoozed, int LeadDays = 0, bool Moved = false, bool SilentDay = false,long? LinkedNote = null);
// The list and its commands share the exact same scheduled or queued occurrence.
public sealed record OccurrenceTarget(long ReminderId,DateTimeOffset At,long? PendingId)
{
    public static OccurrenceTarget? First(Reminder reminder,IEnumerable<PendingAlarm> pending,TimeZoneInfo zone,DateTime? day=null)
    {
        bool Includes(DateTimeOffset at)=>!day.HasValue || TimeZoneInfo.ConvertTime(at,zone).Date==day.Value.Date;
        OccurrenceTarget? first=null;
        if(reminder.Scheduled)
        {
            var scheduled=Schedule.ToUtc(reminder.Due,zone);
            if(Includes(scheduled))first=new(reminder.Id,scheduled,null);
        }
        foreach(var alarm in pending)
        {
            if(alarm.ReminderId!=reminder.Id || !Includes(alarm.AvailableAt))continue;
            if(first is null || alarm.AvailableAt<first.At ||
               (alarm.AvailableAt==first.At && (first.PendingId is null || alarm.Id<first.PendingId)))
                first=new(reminder.Id,alarm.AvailableAt,alarm.Id);
        }
        return first;
    }
}

public sealed record HistoryEntry(string Title, string Action, DateTimeOffset At);
public sealed record ReminderSnapshot(List<Reminder> Reminders, List<PendingAlarm> Pending);
public enum AlarmAction { Complete, Skip, Snooze }

public static class Schedule
{
    public static DateTimeOffset ToUtc(DateTime wall, TimeZoneInfo zone)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        // Move a nonexistent wall time to the first valid minute. In a repeated hour, use the first occurrence.
        while (zone.IsInvalidTime(wall)) wall = wall.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max() : zone.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset).ToUniversalTime();
    }
    public static int WeekBit(DayOfWeek day) => 1 << (int)day;
    public static void Validate(Reminder r)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Id < 0 || string.IsNullOrWhiteSpace(r.Title) || r.Title.Length > 200 || r.Notes is null || r.Notes.Length > 12000 ||
            r.Category is null || r.Category.Length > 80 || !new[]{"Düşük","Normal","Yüksek","Kritik"}.Contains(r.Priority) ||
            !Enum.IsDefined(r.Repeat) || !Enum.IsDefined(r.State) || r.Interval is < 1 or > 365 ||
            r.Anchor.Year is < 1900 or > 9998 || r.Due.Year is < 1900 or > 9998 || r.Due < r.Anchor ||
            (r.EndDate is DateTime end && (end.Year is < 1900 or > 9998 || end.Date < r.Anchor.Date || (r.Scheduled && end.Date < r.Due.Date))) || r.WeekMask is < 1 or > 127)
            throw new ArgumentException("Hatırlatma bilgileri geçersiz. Tarih, başlık ve tekrar seçeneklerini kontrol et.");
        if (r.AfterCompletion && r.Repeat is not (RepeatKind.Minutes or RepeatKind.Hours or RepeatKind.Daily or RepeatKind.Weekly or RepeatKind.Monthly or RepeatKind.Yearly))
            throw new ArgumentException("Tamamlamadan saymak için aralıklı bir tekrar seç.");
        if (r.DayOnly && r.Repeat is RepeatKind.Minutes or RepeatKind.Hours)
            throw new ArgumentException("Günlük iş için dakika veya saat tekrarı seçilemez.");
        if (r.LeadDays != NormalizeLeads(r.LeadDays) || r.LinkedNote is <= 0) throw new ArgumentException("Ön uyarı veya bağlı not geçersiz.");
        var excluded=ParseExceptions(r.Exceptions);
        if(r.Exceptions!=FormatExceptions(excluded) || (r.Scheduled && excluded.Contains(r.Due.Date)))
            throw new ArgumentException("Atlanacak tarihler geçersiz veya sıradaki alarm atlanacak bir tarihe denk geliyor.");
        if (r.Repeat == RepeatKind.SelectedWeekdays && (r.WeekMask & WeekBit(r.Anchor.DayOfWeek)) == 0)
            throw new ArgumentException("İlk tarih seçilen haftanın günlerinden biri olmalı.");
        if (r.Repeat == RepeatKind.Weekdays && r.Anchor.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            throw new ArgumentException("Hafta içi hatırlatması için bir hafta içi günü seç.");
        if (r.Repeat == RepeatKind.MonthEnd && r.Anchor.Day != DateTime.DaysInMonth(r.Anchor.Year,r.Anchor.Month))
            throw new ArgumentException("Ay sonu tekrarı için ilk tarihi ayın son günü seç.");
    }
    private static DateTime? Limit(Reminder r, DateTime candidate) => candidate.Year > 9998 ||
        (r.EndDate is DateTime end && candidate.Date > end.Date) ? null : candidate;

    public static string NormalizeLeads(string value)
    {
        if (value == null || value.Length > 120) throw new ArgumentException("Ön uyarılar geçersiz.");
        var days = new SortedSet<int>();
        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var day) || day < 1 || day > 366)
                throw new ArgumentException("Ön uyarıları 1–366 arasında gün sayıları olarak gir.");
            days.Add(day);
        }
        if (days.Count > 10) throw new ArgumentException("En fazla 10 ön uyarı seç.");
        return string.Join(",", days);
    }

    public static HashSet<DateTime> ParseExceptions(string value)
    {
        if(value is null || value.Length>4026)throw new ArgumentException("En fazla 366 atlanacak tarih eklenebilir.");
        var result=new HashSet<DateTime>();
        if(value.Length==0)return result;
        foreach(var token in value.Split(';'))
        {
            if(!DateTime.TryParseExact(token,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date) || date.Year is < 1900 or > 9998)
                throw new ArgumentException("Atlanacak tarihler geçersiz.");
            result.Add(date.Date);
            if(result.Count>366)throw new ArgumentException("En fazla 366 atlanacak tarih eklenebilir.");
        }
        return result;
    }

    public static string FormatExceptions(IEnumerable<DateTime> dates) => string.Join(';',dates.Select(d=>d.Date).Distinct().OrderBy(d=>d).Select(d=>d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)));

    public static DateTime? FirstEligible(Reminder r,TimeZoneInfo zone)
    {
        if(!ParseExceptions(r.Exceptions).Contains(r.Anchor.Date))return Limit(r,r.Anchor);
        return NextAfter(r with{Due=r.Anchor},ToUtc(r.Anchor,zone),zone);
    }

    public static IReadOnlyList<DateTime> Preview(Reminder r,TimeZoneInfo zone,int count=10)
    {
        if(count is < 1 or > 50)throw new ArgumentOutOfRangeException(nameof(count));
        Validate(r);
        var result=new List<DateTime>();
        DateTime? due=r.Scheduled?r.Due:null;
        while(due is DateTime date && result.Count<count)
        {
            result.Add(date);
            due=NextAfter(r with{Due=date},ToUtc(date,zone),zone);
        }
        return result;
    }

    // Advance from the original anchor, not the completion/snooze time. Coalesce missed repeats.
    public static DateTime? NextAfter(Reminder r, DateTimeOffset now, TimeZoneInfo zone)
    {
        var excluded=ParseExceptions(r.Exceptions);
        var next=NextRawAfter(r,now,zone);
        while(next is DateTime date && excluded.Contains(date.Date))
        {
            // Skip the whole excluded day, even for minute schedules. At most 366 dates are skipped.
            var end=date.Date.AddDays(1).AddTicks(-1);
            r=r with{Due=end};
            next=NextRawAfter(r,ToUtc(end,zone),zone);
        }
        return next;
    }

    private static DateTime? NextRawAfter(Reminder r, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (r.Repeat == RepeatKind.Once) return null;
        var a = DateTime.SpecifyKind(r.Anchor, DateTimeKind.Unspecified);
        var localNow = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var limit = r.Due > localNow ? r.Due : localNow;
        int step = Math.Max(1, r.Interval);
        try
        {
            if (r.Repeat is RepeatKind.Weekdays or RepeatKind.SelectedWeekdays)
            {
                int mask = r.Repeat == RepeatKind.Weekdays ? 62 : r.WeekMask;
                var c = limit.Date.Add(a.TimeOfDay);
                if (c <= limit) c = c.AddDays(1);
                if (c < a) c = a;
                for (int i=0; i<8; i++, c=c.AddDays(1))
                    if ((mask & WeekBit(c.DayOfWeek)) != 0 && ToUtc(c,zone)>now) return Limit(r,c);
                return null;
            }
            long n = r.Repeat switch
            {
                RepeatKind.Minutes => (long)Math.Floor((limit-a).TotalMinutes/step),
                RepeatKind.Hours => (long)Math.Floor((limit-a).TotalHours/step),
                RepeatKind.Daily => (long)Math.Floor((limit-a).TotalDays/step),
                RepeatKind.Weekly => (long)Math.Floor((limit-a).TotalDays/(7d*step)),
                RepeatKind.Monthly or RepeatKind.MonthEnd or RepeatKind.MonthlyNthWeekday => ((limit.Year-a.Year)*12L+limit.Month-a.Month)/step,
                RepeatKind.Yearly => (limit.Year-a.Year)/step,
                _ => throw new ArgumentException("Geçersiz tekrar türü")
            };
            n=Math.Max(0,n);
            // Large gaps are skipped mathematically, not by replaying every occurrence.
            // A fifth weekday may be absent from many consecutive target months.
            for (int correction=0; correction<4800; correction++,n++)
            {
                DateTime? c = r.Repeat switch
                {
                    RepeatKind.Minutes => a.AddMinutes(n*(double)step),
                    RepeatKind.Hours => a.AddHours(n*(double)step),
                    RepeatKind.Daily => a.AddDays(n*(double)step),
                    RepeatKind.Weekly => a.AddDays(n*7d*step),
                    RepeatKind.Monthly => a.AddMonths(checked((int)(n*step))),
                    RepeatKind.Yearly => a.AddYears(checked((int)(n*step))),
                    RepeatKind.MonthEnd => LastDay(a.AddMonths(checked((int)(n*step)))),
                    RepeatKind.MonthlyNthWeekday => NthWeekday(a,a.AddMonths(checked((int)(n*step)))),
                    _ => null
                };
                if (c is DateTime candidate && candidate>limit && ToUtc(candidate,zone)>now) return Limit(r,candidate);
            }
            return null;
        }
        catch (ArgumentOutOfRangeException) { return null; }
        catch (OverflowException) { return null; }
    }
    private static DateTime LastDay(DateTime d) => new DateTime(d.Year,d.Month,DateTime.DaysInMonth(d.Year,d.Month)).Add(d.TimeOfDay);
    private static DateTime? NthWeekday(DateTime anchor, DateTime month)
    {
        var first=new DateTime(month.Year,month.Month,1);
        int day=1+((int)anchor.DayOfWeek-(int)first.DayOfWeek+7)%7+7*((anchor.Day-1)/7);
        return day>DateTime.DaysInMonth(month.Year,month.Month)?null:new DateTime(month.Year,month.Month,day).Add(anchor.TimeOfDay);
    }
    public static string RepeatLabel(Reminder r) => r.Repeat switch
    {
        RepeatKind.Once=>"Tek sefer", RepeatKind.Weekdays=>"Hafta içi", RepeatKind.SelectedWeekdays=>"Seçili günler",
        RepeatKind.MonthEnd=>r.Interval==1?"Ayın son günü":$"Her {r.Interval} ayın son günü",
        RepeatKind.MonthlyNthWeekday=>r.Interval==1?"Ayın sıralı günü":$"Her {r.Interval} ayda bir · ayın sıralı günü",
        _=>r.Interval==1?r.Repeat switch {RepeatKind.Minutes=>"Her dakika",RepeatKind.Hours=>"Her saat",RepeatKind.Daily=>"Her gün",RepeatKind.Weekly=>"Her hafta",RepeatKind.Monthly=>"Her ay",RepeatKind.Yearly=>"Her yıl",_=>""}:
        $"Her {r.Interval} "+(r.Repeat switch {RepeatKind.Minutes=>"dakika",RepeatKind.Hours=>"saat",RepeatKind.Daily=>"gün",RepeatKind.Weekly=>"hafta",RepeatKind.Monthly=>"ay",RepeatKind.Yearly=>"yıl",_=>""})
    };
}
