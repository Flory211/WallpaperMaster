using TimeWallpaper.Core;
using static System.DayOfWeek;

var monday = new DateTime(2026, 11, 23);
var morning = Rule(Monday, 8);
var evening = Rule(Monday, 18, 22);
var later = Rule(Wednesday, 10);
var overnight = Rule(Monday, 22, 6);
var sunday = Rule(Sunday, 22, 6);
var secondMonitor = Rule(Monday, 20, monitor: "B");
var inside = Rule(Monday, 20);
var boundary = Rule(Tuesday, 6, 8);
var nextMonday = Rule(Monday, 5);
var sameStart = Rule(Monday, 18, 20);
var equal = Rule(Monday, 18, 18);

Check("Момент смены включительно", At(monday.AddHours(8), morning, evening) == morning);
Check("До смены действует предыдущее недельное правило", At(monday.AddHours(7), morning) == morning);
Check("Момент смены действует до следующего начала на другом дне", At(monday.AddDays(1), morning, later) == morning);
Check("Начало периода включительно", At(monday.AddHours(18), morning, evening) == evening);
Check("Конец периода не включён, утреннее правило не возвращается", At(monday.AddHours(22), morning, evening) is null);
Check("Период через полночь", At(monday.AddHours(29), overnight) == overnight && At(monday.AddHours(30), overnight) is null);
Check("Период с воскресенья на понедельник", Schedule.Active([sunday], "A", monday.AddHours(5))?.Start == monday.AddHours(-2));
Check("Конфликту сопоставлены оба правила", Schedule.Conflicts([evening, inside]).Single() == (evening, inside));
Check("Конфликт через границу недели", Schedule.Conflicts([sunday, nextMonday]).Count == 1);
Check("Конфликт у двух периодов через полночь", Schedule.Conflicts([overnight, Rule(Tuesday, 5, 8)]).Count == 1);
Check("Два периода с общей границей допустимы", Schedule.Conflicts([overnight, boundary]).Count == 0);
Check("Смена до начала периода допустима", Schedule.Conflicts([morning, evening]).Count == 0);
Check("Одновременное начало конфликтует", Schedule.Conflicts([evening, sameStart]).Count == 1);
Check("Одинаковое начало и конец запрещены", equal.ValidationError() != null);
Check("Два монитора независимы", Schedule.Conflicts([evening, secondMonitor]).Count == 0
    && At(monday.AddHours(20), evening, secondMonitor) == evening
    && Schedule.Active([evening, secondMonitor], "b", monday.AddHours(20))?.Rule == secondMonitor);
Check("После пропущенных смен применяется последняя актуальная", At(monday.AddDays(3), morning, evening, later) == later);
Check("Следующая смена после последнего начала недели", Schedule.Next([morning, sunday], "A", monday.AddDays(6).AddHours(22)) == monday.AddDays(7).AddHours(8));
Check("У монитора без правил нет смен", Schedule.Next([secondMonitor], "A", monday) is null);

Rule? At(DateTime time, params Rule[] rules) => Schedule.Active(rules, "A", time)?.Rule;

static Rule Rule(DayOfWeek day, int start, int? end = null, string monitor = "A") =>
    new(Guid.NewGuid(), monitor, day, new TimeOnly(start, 0), end is int hour ? new TimeOnly(hour, 0) : null,
        SourceKind.File, "C:\\Фото\\Обои.jpg");

static void Check(string label, bool condition)
{
    Console.WriteLine((condition ? "OK  " : "FAIL  ") + label);
    if (!condition)
        Environment.ExitCode = 1;
}
