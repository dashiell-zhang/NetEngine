using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Common;

/// <summary>
/// 提供任务配置校验与调度共用的 Cron 解析能力
/// </summary>
public partial class CronHelper
{

    /// <summary>
    /// 校验 Cron 语法，使用与调度相同的解析规则
    /// </summary>
    public static void Validate(string cronExpression)
    {

        _ = new CronExpression(cronExpression);

    }


    /// <summary>
    /// 获取当前时间之后下一次触发时间
    /// </summary>
    /// <param name="cronExpression"></param>
    /// <returns>下一次触发时间，没有后续触发点时返回 null</returns>
    public static DateTimeOffset? GetNextOccurrence(string cronExpression)
    {
        return GetNextOccurrence(cronExpression, DateTimeOffset.UtcNow);
    }



    /// <summary>
    /// 获取给定时间之后下一次触发时间
    /// </summary>
    /// <param name="cronExpression"></param>
    /// <param name="afterTimeUtc"></param>
    /// <returns>下一次触发时间，没有后续触发点时返回 null</returns>
    public static DateTimeOffset? GetNextOccurrence(string cronExpression, DateTimeOffset afterTimeUtc)
    {
        return new CronExpression(cronExpression).GetTimeAfter(afterTimeUtc, TimeZoneInfo.Local);
    }



    /// <summary>
    /// 获取当前时间之后最多 N 次触发时间
    /// </summary>
    /// <param name="cronExpression"></param>
    /// <param name="count"></param>
    /// <returns></returns>
    public static List<DateTimeOffset> GetNextOccurrences(string cronExpression, int count)
    {
        return GetNextOccurrences(cronExpression, DateTimeOffset.UtcNow, count);
    }



    /// <summary>
    /// 获取给定时间之后最多 N 次触发时间
    /// </summary>
    /// <param name="cronExpression"></param>
    /// <param name="afterTimeUtc"></param>
    /// <returns></returns>
    public static List<DateTimeOffset> GetNextOccurrences(string cronExpression, DateTimeOffset afterTimeUtc, int count)
    {
        CronExpression cron = new(cronExpression);

        List<DateTimeOffset> dateTimeOffsets = [];

        for (int i = 0; i < count; i++)
        {
            if (cron.GetTimeAfter(afterTimeUtc, TimeZoneInfo.Local) is not { } nextTime)
            {
                break;
            }

            dateTimeOffsets.Add(nextTime);
            afterTimeUtc = nextTime;
        }

        return dateTimeOffsets;
    }



    private partial class CronExpression
    {

        private const int Second = 0;

        private const int Minute = 1;

        private const int Hour = 2;

        private const int DayOfMonth = 3;

        private const int Month = 4;

        private const int DayOfWeek = 5;

        private const int Year = 6;

        private const int NoSpec = -1;

        private SortedSet<int> seconds = null!;

        private SortedSet<int> minutes = null!;

        private SortedSet<int> hours = null!;

        private SortedSet<int> daysOfMonth = null!;

        private SortedSet<int> months = null!;

        private SortedSet<int> daysOfWeek = null!;

        private SortedSet<int> years = null!;

        private bool lastdayOfWeek;

        private int everyNthWeek;

        private int nthdayOfWeek;

        private bool lastdayOfMonth;

        private bool nearestWeekday;

        private int lastdayOffset;

        private static readonly Dictionary<string, int> monthMap = new(20);

        private static readonly Dictionary<string, int> dayMap = new(60);

        private static readonly int MaxYear = DateTime.Now.Year + 100;

        private static readonly char[] splitSeparators = [' ', '\t', '\r', '\n'];

        private static readonly char[] commaSeparator = [','];


        private static readonly Regex regex = MyRegex();


        /// <summary>
        /// 类型初始化时一次性建立名称映射，避免并发校验读取未完成的字典
        /// </summary>
        static CronExpression()
        {

            foreach (var pair in new[] { "JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC" }.Select((name, index) => (name, index)))
            {
                monthMap.Add(pair.name, pair.index);
            }
            foreach (var pair in new[] { "SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT" }.Select((name, index) => (name, index)))
            {
                dayMap.Add(pair.name, pair.index + 1);
            }

        }


        /// <summary>
        /// 解析当前实例的表达式，解析状态不与其他调用共享
        /// </summary>
        public CronExpression(string cronExpression)
        {
            if (cronExpression == null)
            {
                throw new ArgumentException("cronExpression 不能为空");
            }

            BuildExpression(CultureInfo.InvariantCulture.TextInfo.ToUpper(cronExpression));
        }





        /// <summary>
        /// 解析六个必填字段和可选的年份字段
        /// </summary>
        /// <param name="expression"></param>
        /// <exception cref="FormatException"></exception>
        private void BuildExpression(string expression)
        {

            try
            {
                string[] fields = expression.Split(splitSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (fields.Length is < 6 or > 7)
                {
                    throw new FormatException("Cron 表达式必须包含 6 或 7 个字段");
                }

                seconds ??= [];
                minutes ??= [];
                hours ??= [];
                daysOfMonth ??= [];
                months ??= [];
                daysOfWeek ??= [];
                years ??= [];

                for (int exprOn = Second; exprOn < fields.Length; exprOn++)
                {
                    string expr = fields[exprOn];

                    if (exprOn == DayOfMonth && expr.Contains('W') && expr.Contains(','))
                    {
                        throw new FormatException($"Cron 表达式“{expression}”的日字段含 W 时不能使用逗号列表");
                    }
                    if (exprOn == DayOfMonth && expr.Contains('L') && expr.Length > 1 && expr.Contains(','))
                    {
                        throw new FormatException("不支持在月份的其他日期指定“L”和“LW”");
                    }
                    if (exprOn == DayOfWeek && expr.Contains('L') && expr.Length > 1 && expr.Contains(','))
                    {
                        throw new FormatException("不支持在一周的其他日期指定“L”");
                    }
                    if (exprOn == DayOfWeek && expr.Contains('#') && expr.Contains(','))
                    {
                        throw new FormatException($"Cron 表达式“{expression}”的星期字段含 # 时只能指定一个星期，不能使用逗号列表");
                    }
                    if (exprOn == DayOfWeek && expr.Contains('#') && expr.IndexOf('#', expr.IndexOf('#') + 1) != -1)
                    {
                        throw new FormatException("不支持指定多个“第N”天。");
                    }

                    string[] vTok = expr.Split(commaSeparator);
                    foreach (string v in vTok)
                    {
                        // 显式步长必须为正数，解析器内部仍用零表示未指定步长
                        int slash = v.IndexOf('/');
                        int step = 1;
                        if (slash >= 0 && (!int.TryParse(v.AsSpan(slash + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out step) || step <= 0))
                        {
                            throw new FormatException($"Cron 字段“{v}”中 / 后的步长必须是正整数");
                        }
                        StoreExpressionVals(0, v, exprOn, step);
                        if (exprOn == DayOfWeek && vTok.Length > 1 && everyNthWeek > 1)
                        {
                            throw new FormatException($"Cron 表达式“{expression}”的星期项“{v}”指定了跨周间隔，不能使用逗号列表");
                        }
                    }
                }

                if (fields.Length == 6)
                {
                    StoreExpressionVals(0, "*", Year);
                }

                var dow = GetSet(DayOfWeek);
                var dom = GetSet(DayOfMonth);

                bool dayOfMSpec = !dom.Contains(NoSpec);
                bool dayOfWSpec = !dow.Contains(NoSpec);

                if (dayOfMSpec && !dayOfWSpec)
                {
                    // skip
                }
                else if (dayOfWSpec && !dayOfMSpec)
                {
                    // skip
                }
                else
                {
                    throw new FormatException("不支持同时指定星期和日参数。");
                }
            }
            catch (FormatException)
            {
                throw;
            }
            catch (Exception e)
            {
                throw new FormatException($"非法的 cron 表达式格式 ({e.Message})", e);
            }

        }



        /// <summary>
        /// 解析字段中的单个规则，按字段范围校验取值并展开范围、步长和通配符
        /// </summary>
        /// <param name="pos">The position.</param>
        /// <param name="s">The string to traverse.</param>
        /// <param name="type">The type of value.</param>
        /// <param name="rangeStep">范围或通配符的步长，省略时为 1</param>
        /// <returns></returns>
        private int StoreExpressionVals(int pos, string s, int type, int rangeStep = 1)
        {
            int i = SkipWhiteSpace(pos, s);
            if (i >= s.Length)
            {
                return i;
            }
            char c = s[i];
            if (c >= 'A' && c <= 'Z' && !s.Equals("L") && !s.Equals("LW") && !regex.IsMatch(s))
            {
                string sub = s.Substring(i, 3);
                int sval;
                int eval = -1;
                if (type == Month)
                {
                    sval = GetMonthNumber(sub) + 1;
                    if (sval <= 0)
                    {
                        throw new FormatException($"无效的月份值：'{sub}'");
                    }
                    if (s.Length > i + 3)
                    {
                        c = s[i + 3];
                        if (c == '/')
                        {
                            return CheckNext(i + 3, s, sval, type, rangeStep);
                        }
                        if (c == '-')
                        {
                            i += 4;
                            sub = s.Substring(i, 3);
                            eval = GetMonthNumber(sub) + 1;
                            if (eval <= 0)
                            {
                                throw new FormatException(
                                    $"无效的月份值： '{sub}'");
                            }
                        }
                    }
                }
                else if (type == DayOfWeek)
                {
                    sval = GetDayOfWeekNumber(sub);
                    if (sval < 0)
                    {
                        throw new FormatException($"无效的星期几值： '{sub}'");
                    }
                    if (s.Length > i + 3)
                    {
                        c = s[i + 3];
                        if (c == '-')
                        {
                            i += 4;
                            sub = s.Substring(i, 3);
                            eval = GetDayOfWeekNumber(sub);
                            if (eval < 0)
                            {
                                throw new FormatException(
                                    $"无效的星期几值： '{sub}'");
                            }
                        }
                        else if (c == '#')
                        {
                            try
                            {
                                i += 4;
                                nthdayOfWeek = Convert.ToInt32(s[i..], CultureInfo.InvariantCulture);
                                if (nthdayOfWeek is < 1 or > 5)
                                {
                                    throw new FormatException("周的第n天小于1或大于5");
                                }
                            }
                            catch (Exception)
                            {
                                throw new FormatException("1 到 5 之间的数值必须跟在“#”选项后面");
                            }
                        }
                        else if (c == '/')
                        {
                            try
                            {
                                i += 4;
                                everyNthWeek = Convert.ToInt32(s[i..], CultureInfo.InvariantCulture);
                                if (everyNthWeek is < 1 or > 5)
                                {
                                    throw new FormatException("每个星期<1或>5");
                                }
                            }
                            catch (Exception)
                            {
                                throw new FormatException("1 到 5 之间的数值必须跟在 '/' 选项后面");
                            }
                        }
                        else if (c == 'L')
                        {
                            lastdayOfWeek = true;
                            i++;
                        }
                        else
                        {
                            throw new FormatException($"此位置的非法字符：'{sub}'");
                        }
                    }
                }
                else
                {
                    throw new FormatException($"此位置的非法字符：'{sub}'");
                }
                if (eval != -1)
                {
                    int endOfRange = i + 3;
                    if (endOfRange < s.Length && s[endOfRange] != '/')
                    {
                        throw new FormatException($"Cron 范围“{s}”的结束名称后只能指定 /步长");
                    }
                    AddToSet(sval, eval, rangeStep, type);
                    return s.Length;
                }
                GetSet(type).Add(sval);
                return i + 3;
            }

            if (c == '?')
            {
                i++;
                if (i != s.Length)
                {
                    throw new FormatException("'?' 后的非法字符: " + s[i]);
                }
                if (type != DayOfWeek && type != DayOfMonth)
                {
                    throw new FormatException(
                        "'?' 只能为月日或周日指定。");
                }
                GetSet(type).Add(NoSpec);
                return i;
            }

            if (c == '*')
            {
                if (i + 1 < s.Length && s[i + 1] != '/')
                {
                    throw new FormatException("星号后的非法字符：" + s);
                }
                CheckIncrementRange(rangeStep, type);
                var (_, min, max) = GetFieldRange(type);
                AddToSet(min, max, rangeStep, type);
                return s.Length;
            }
            if (c == 'L')
            {
                i++;
                if (type == DayOfMonth)
                {
                    lastdayOfMonth = true;
                }
                if (type == DayOfWeek)
                {
                    AddToSet(7, 7, 0, type);
                }
                if (type == DayOfMonth && s.Length > i)
                {
                    c = s[i];
                    if (c == '-')
                    {
                        ValueSet vs = GetValue(0, s, i + 1);
                        lastdayOffset = vs.theValue;
                        if (lastdayOffset > 30)
                        {
                            throw new FormatException("与最后一天的偏移量必须 <= 30");
                        }
                        i = vs.pos;
                    }
                    if (s.Length > i)
                    {
                        c = s[i];
                        if (c == 'W')
                        {
                            nearestWeekday = true;
                            i++;
                        }
                    }
                }
                return i;
            }
            if (!char.IsAsciiDigit(c))
            {
                throw new FormatException($"意外字符：{c}");
            }

            int start = i;
            while (i < s.Length && char.IsAsciiDigit(s[i]))
            {
                i++;
            }
            int value = int.Parse(s.AsSpan(start, i - start), NumberStyles.None, CultureInfo.InvariantCulture);
            ValidateFieldValue(value, type);
            return CheckNext(i, s, value, type, rangeStep);
        }



        // ReSharper disable once UnusedParameter.Local
        private static void CheckIncrementRange(int incr, int type)
        {
            if (incr > 59 && (type == Second || type == Minute))
            {
                throw new FormatException($"增量 > 60 : {incr}");
            }
            if (incr > 23 && type == Hour)
            {
                throw new FormatException($"增量 > 24 : {incr}");
            }
            if (incr > 31 && type == DayOfMonth)
            {
                throw new FormatException($"增量 > 31 : {incr}");
            }
            if (incr > 7 && type == DayOfWeek)
            {
                throw new FormatException($"增量 > 7 : {incr}");
            }
            if (incr > 12 && type == Month)
            {
                throw new FormatException($"增量 > 12 : {incr}");
            }
        }



        /// <summary>
        /// 解析数字起点后的范围、步长或特殊后缀
        /// </summary>
        /// <param name="pos">The position.</param>
        /// <param name="s">The string to check.</param>
        /// <param name="val">The value.</param>
        /// <param name="type">The type to search.</param>
        /// <param name="rangeStep">范围的步长，省略时为 1</param>
        /// <returns></returns>
        private int CheckNext(int pos, string s, int val, int type, int rangeStep)
        {
            int end = -1;
            int i = pos;

            if (i >= s.Length)
            {
                AddToSet(val, end, -1, type);
                return i;
            }

            char c = s[pos];

            if (c == 'L')
            {
                if (type == DayOfWeek)
                {
                    if (val < 1 || val > 7)
                    {
                        throw new FormatException("星期日值必须介于1和7之间");
                    }
                    lastdayOfWeek = true;
                }
                else
                {
                    throw new FormatException($"'L' 选项在这里无效。(位置={i})");
                }
                var data = GetSet(type);
                data.Add(val);
                i++;
                return i;
            }

            if (c == 'W')
            {
                if (type == DayOfMonth)
                {
                    nearestWeekday = true;
                }
                else
                {
                    throw new FormatException($"'W' 选项在这里无效。 (位置={i})");
                }
                if (val > 31)
                {
                    throw new FormatException("'W' 选项对于大于 31 的值（一个月中的最大天数）没有意义");
                }

                var data = GetSet(type);
                data.Add(val);
                i++;
                return i;
            }

            if (c == '#')
            {
                if (type != DayOfWeek)
                {
                    throw new FormatException($"'#' 选项在这里无效。 (位置={i})");
                }
                i++;
                try
                {
                    nthdayOfWeek = Convert.ToInt32(s[i..], CultureInfo.InvariantCulture);
                    if (nthdayOfWeek is < 1 or > 5)
                    {
                        throw new FormatException("周的第n天小于1或大于5");
                    }
                }
                catch (Exception)
                {
                    throw new FormatException("1 到 5 之间的数值必须跟在“#”选项后面");
                }

                var data = GetSet(type);
                data.Add(val);
                i++;
                return i;
            }

            if (c == 'C')
            {
                if (type == DayOfWeek)
                {

                }
                else if (type == DayOfMonth)
                {

                }
                else
                {
                    throw new FormatException($"'C' 选项在这里无效。(位置={i})");
                }
                var data = GetSet(type);
                data.Add(val);
                i++;
                return i;
            }

            if (c == '-')
            {
                int slash = s.IndexOf('/', i + 1);
                int endOfRange = slash < 0 ? s.Length : slash;
                if (!int.TryParse(s.AsSpan(i + 1, endOfRange - i - 1), NumberStyles.None, CultureInfo.InvariantCulture, out end))
                {
                    throw new FormatException($"Cron 范围“{s}”的结束值必须是整数");
                }
                ValidateFieldValue(end, type);
                AddToSet(val, end, rangeStep, type);
                return s.Length;
            }

            if (c == '/')
            {
                if (i + 1 >= s.Length || s[i + 1] == ' ' || s[i + 1] == '\t')
                {
                    throw new FormatException("\'/\' 后面必须跟一个整数。");
                }

                i++;
                c = s[i];
                int v2 = Convert.ToInt32(c.ToString(), CultureInfo.InvariantCulture);
                i++;
                if (i >= s.Length)
                {
                    CheckIncrementRange(v2, type);
                    AddToSet(val, end, v2, type);
                    return i;
                }
                c = s[i];
                if (c >= '0' && c <= '9')
                {
                    ValueSet vs = GetValue(v2, s, i);
                    int v3 = vs.theValue;
                    CheckIncrementRange(v3, type);
                    AddToSet(val, end, v3, type);
                    i = vs.pos;
                    return i;
                }
                throw new FormatException($"意外的字符 '{c}' 后 '/'");
            }

            AddToSet(val, end, 0, type);
            i++;
            return i;
        }



        /// <summary>
        /// Skips the white space.
        /// </summary>
        /// <param name="i">The i.</param>
        /// <param name="s">The s.</param>
        /// <returns></returns>
        private static int SkipWhiteSpace(int i, string s)
        {
            for (; i < s.Length && (s[i] == ' ' || s[i] == '\t'); i++)
            {
            }

            return i;
        }



        /// <summary>
        /// 获取字段的名称和允许的数字范围
        /// </summary>
        private static (string Name, int Min, int Max) GetFieldRange(int type)
        {

            return type switch
            {
                Second => ("秒", 0, 59),
                Minute => ("分钟", 0, 59),
                Hour => ("小时", 0, 23),
                DayOfMonth => ("日", 1, 31),
                Month => ("月份", 1, 12),
                DayOfWeek => ("星期", 1, 7),
                Year => ("年份", 1970, MaxYear),
                _ => throw new ArgumentOutOfRangeException(nameof(type))
            };

        }


        /// <summary>
        /// 校验表达式中的数字值和范围端点
        /// </summary>
        private static void ValidateFieldValue(int value, int type)
        {

            var (name, min, max) = GetFieldRange(type);
            if (value < min || value > max)
            {
                throw new FormatException($"Cron 的{name}字段值 {value} 超出范围，允许范围为 {min} 到 {max}");
            }

        }


        /// <summary>
        /// 将单值或按步长展开的范围加入字段取值集合
        /// </summary>
        private void AddToSet(int val, int end, int incr, int type)
        {

            var data = GetSet(type);
            if (incr <= 0)
            {
                data.Add(val);
                return;
            }

            int startAt = val;
            int stopAt = end == -1 ? GetFieldRange(type).Max : end;

            int max = -1;
            if (stopAt < startAt)
            {
                max = type switch
                {
                    Second => 60,
                    Minute => 60,
                    Hour => 24,
                    Month => 12,
                    DayOfWeek => 7,
                    DayOfMonth => 31,
                    Year => throw new ArgumentException("开始年份必须小于停止年份"),
                    _ => throw new ArgumentException("遇到意外的类型"),
                };
                stopAt += max;
            }

            for (long i = startAt; i <= stopAt; i += incr)
            {
                if (max == -1)
                {
                    data.Add((int)i);
                }
                else
                {
                    int i2 = (int)(i % max);
                    if (i2 == 0 && (type == Month || type == DayOfWeek || type == DayOfMonth))
                    {
                        i2 = max;
                    }

                    data.Add(i2);
                }
            }
        }



        /// <summary>
        /// Gets the set of given type.
        /// </summary>
        /// <param name="type">The type of set to get.</param>
        /// <returns></returns>
        private SortedSet<int> GetSet(int type)
        {
            return type switch
            {
                Second => seconds,
                Minute => minutes,
                Hour => hours,
                DayOfMonth => daysOfMonth,
                Month => months,
                DayOfWeek => daysOfWeek,
                Year => years,
                _ => throw new ArgumentOutOfRangeException("CronHelper.CronExpression.GetSet:" + type),
            };
        }



        /// <summary>
        /// Gets the value.
        /// </summary>
        /// <param name="v">The v.</param>
        /// <param name="s">The s.</param>
        /// <param name="i">The i.</param>
        /// <returns></returns>
        private static ValueSet GetValue(int v, string s, int i)
        {
            char c = s[i];
            StringBuilder s1 = new(v.ToString(CultureInfo.InvariantCulture));
            while (c >= '0' && c <= '9')
            {
                s1.Append(c);
                i++;
                if (i >= s.Length)
                {
                    break;
                }
                c = s[i];
            }
            ValueSet val = new();
            if (i < s.Length)
            {
                val.pos = i;
            }
            else
            {
                val.pos = i + 1;
            }
            val.theValue = Convert.ToInt32(s1.ToString(), CultureInfo.InvariantCulture);
            return val;
        }



        /// <summary>
        /// Gets the month number.
        /// </summary>
        /// <param name="s">The string to map with.</param>
        /// <returns></returns>
        private static int GetMonthNumber(string s)
        {
            return monthMap.TryGetValue(s, out int value) ? value : -1;
        }



        /// <summary>
        /// Gets the day of week number.
        /// </summary>
        /// <param name="s">The s.</param>
        /// <returns></returns>
        private static int GetDayOfWeekNumber(string s)
        {
            if (dayMap.TryGetValue(s, out int value))
            {
                return value;
            }

            return -1;
        }



        /// <summary>
        /// 按指定时区的本地日历查找给定时刻之后的下一次触发时间
        /// </summary>
        /// <param name="afterTimeUtc">开始搜索的 UTC 时间</param>
        /// <param name="timeZoneInfo">调度使用的时区</param>
        /// <returns></returns>
        public DateTimeOffset? GetTimeAfter(DateTimeOffset afterTimeUtc, TimeZoneInfo timeZoneInfo)
        {

            // Cron 精确到秒，从严格晚于输入时间的第一个整秒开始搜索
            var firstCandidate = CreateDateTimeWithoutMillis(afterTimeUtc).AddSeconds(1);
            DateTimeOffset d = TimeZoneInfo.ConvertTime(firstCandidate, timeZoneInfo);
            if (timeZoneInfo.IsAmbiguousTime(d.DateTime) && d.Offset != timeZoneInfo.GetAmbiguousTimeOffsets(d.DateTime).Min())
            {
                // 回拨前第一次经过重复时段时，整段本地时间的第二次出现都还在未来
                d = FindOutsideTransition(d, -1, timeZoneInfo.IsAmbiguousTime).AddSeconds(1);
            }
            var firstLocalTime = d.DateTime;

            while (true)
            {
                SortedSet<int> st;
                int t;
                int sec = d.Second;

                st = seconds.GetViewBetween(sec, 9999999);
                if (st.Count > 0)
                {
                    sec = st.First();
                }
                else
                {
                    sec = seconds.First();
                    d = d.AddMinutes(1);
                }
                d = new(d.Year, d.Month, d.Day, d.Hour, d.Minute, sec, d.Millisecond, d.Offset);

                int min = d.Minute;
                int hr = d.Hour;
                t = -1;

                st = minutes.GetViewBetween(min, 9999999);
                if (st.Count > 0)
                {
                    t = min;
                    min = st.First();
                }
                else
                {
                    min = minutes.First();
                    hr++;
                }
                if (min != t)
                {
                    d = new(d.Year, d.Month, d.Day, d.Hour, min, 0, d.Millisecond, d.Offset);
                    d = SetCalendarHour(d, hr);
                    continue;
                }
                d = new(d.Year, d.Month, d.Day, d.Hour, min, d.Second, d.Millisecond, d.Offset);

                hr = d.Hour;
                int day = d.Day;
                t = -1;

                st = hours.GetViewBetween(hr, 9999999);
                if (st.Count > 0)
                {
                    t = hr;
                    hr = st.First();
                }
                else
                {
                    hr = hours.First();
                    day++;
                }
                if (hr != t)
                {
                    int daysInMonth = DateTime.DaysInMonth(d.Year, d.Month);
                    if (day > daysInMonth)
                    {
                        d = new DateTimeOffset(d.Year, d.Month, daysInMonth, d.Hour, 0, 0, d.Millisecond, d.Offset).AddDays(day - daysInMonth);
                    }
                    else
                    {
                        d = new(d.Year, d.Month, day, d.Hour, 0, 0, d.Millisecond, d.Offset);
                    }
                    d = SetCalendarHour(d, hr);
                    continue;
                }
                d = new(d.Year, d.Month, d.Day, hr, d.Minute, d.Second, d.Millisecond, d.Offset);

                day = d.Day;
                int mon = d.Month;
                t = -1;
                int tmon = mon;

                bool dayOfMSpec = !daysOfMonth.Contains(NoSpec);
                bool dayOfWSpec = !daysOfWeek.Contains(NoSpec);
                if (dayOfMSpec && !dayOfWSpec)
                {
                    // 逐月获取规则
                    st = daysOfMonth.GetViewBetween(day, 9999999);
                    bool found = st.Count != 0;
                    if (lastdayOfMonth)
                    {
                        if (!nearestWeekday)
                        {
                            t = day;
                            day = GetLastDayOfMonth(mon, d.Year);
                            day -= lastdayOffset;

                            if (t > day)
                            {
                                mon++;
                                if (mon > 12)
                                {
                                    mon = 1;
                                    tmon = 3333; // 确保下面的 mon != tmon 测试失败
                                    d = d.AddYears(1);
                                }
                                day = 1;
                            }
                        }
                        else
                        {
                            t = day;
                            day = GetLastDayOfMonth(mon, d.Year);
                            day -= lastdayOffset;

                            DateTimeOffset tcal = new(d.Year, mon, day, 0, 0, 0, d.Offset);

                            int ldom = GetLastDayOfMonth(mon, d.Year);
                            DayOfWeek dow = tcal.DayOfWeek;

                            if (dow == System.DayOfWeek.Saturday && day == 1)
                            {
                                day += 2;
                            }
                            else if (dow == System.DayOfWeek.Saturday)
                            {
                                day -= 1;
                            }
                            else if (dow == System.DayOfWeek.Sunday && day == ldom)
                            {
                                day -= 2;
                            }
                            else if (dow == System.DayOfWeek.Sunday)
                            {
                                day += 1;
                            }

                            DateTimeOffset nTime = new(tcal.Year, mon, day, hr, min, sec, d.Millisecond, d.Offset);
                            if (nTime.DateTime < firstLocalTime)
                            {
                                day = 1;
                                mon++;
                            }
                        }
                    }
                    else if (nearestWeekday)
                    {
                        t = day;
                        int lastDay = GetLastDayOfMonth(mon, d.Year);
                        day = Math.Min(daysOfMonth.First(), lastDay);
                        DayOfWeek dow = new DateTime(d.Year, mon, day).DayOfWeek;

                        if (dow == System.DayOfWeek.Saturday && day == 1)
                        {
                            day += 2;
                        }
                        else if (dow == System.DayOfWeek.Saturday)
                        {
                            day -= 1;
                        }
                        else if (dow == System.DayOfWeek.Sunday && day == lastDay)
                        {
                            day -= 2;
                        }
                        else if (dow == System.DayOfWeek.Sunday)
                        {
                            day += 1;
                        }

                        if (day < d.Day)
                        {
                            day = 1;
                            mon++;
                        }
                    }
                    else if (found)
                    {
                        t = day;
                        day = st.First();

                        //确保我们不会在短时间内跑得过快，比如二月
                        int lastDay = GetLastDayOfMonth(mon, d.Year);
                        if (day > lastDay)
                        {
                            day = daysOfMonth.First();
                            mon++;
                        }
                    }
                    else
                    {
                        day = daysOfMonth.First();
                        mon++;
                    }

                    if (day != t || mon != tmon)
                    {
                        if (mon > 12)
                        {
                            d = new DateTimeOffset(d.Year, 12, day, 0, 0, 0, d.Offset).AddMonths(mon - 12);
                        }
                        else
                        {
                            //这是为了避免从一个月移动时出现错误
                            //有 30 或 31 天到一个月更少。 导致实例化无效的日期时间。
                            int lDay = DateTime.DaysInMonth(d.Year, mon);
                            if (day <= lDay)
                            {
                                d = new(d.Year, mon, day, 0, 0, 0, d.Offset);
                            }
                            else
                            {
                                d = new DateTimeOffset(d.Year, mon, lDay, 0, 0, 0, d.Offset).AddDays(day - lDay);
                            }
                        }
                        continue;
                    }
                }
                else if (dayOfWSpec && !dayOfMSpec)
                {
                    // 获取星期几规则
                    if (lastdayOfWeek)
                    {

                        int dow = daysOfWeek.First();

                        int cDow = (int)d.DayOfWeek + 1;
                        int daysToAdd = 0;
                        if (cDow < dow)
                        {
                            daysToAdd = dow - cDow;
                        }
                        if (cDow > dow)
                        {
                            daysToAdd = dow + (7 - cDow);
                        }

                        int lDay = GetLastDayOfMonth(mon, d.Year);

                        if (day + daysToAdd > lDay)
                        {

                            if (mon == 12)
                            {

                                d = new DateTimeOffset(d.Year, mon - 11, 1, 0, 0, 0, d.Offset).AddYears(1);
                            }
                            else
                            {
                                d = new(d.Year, mon + 1, 1, 0, 0, 0, d.Offset);
                            }

                            continue;
                        }

                        // 查找本月这一天最后一次出现的日期...
                        while (day + daysToAdd + 7 <= lDay)
                        {
                            daysToAdd += 7;
                        }

                        day += daysToAdd;

                        if (daysToAdd > 0)
                        {
                            d = new(d.Year, mon, day, 0, 0, 0, d.Offset);

                            continue;
                        }
                    }
                    else if (nthdayOfWeek != 0)
                    {

                        int dow = daysOfWeek.First();

                        int cDow = (int)d.DayOfWeek + 1;
                        int daysToAdd = 0;
                        if (cDow < dow)
                        {
                            daysToAdd = dow - cDow;
                        }
                        else if (cDow > dow)
                        {
                            daysToAdd = dow + (7 - cDow);
                        }

                        bool dayShifted = daysToAdd > 0;

                        day += daysToAdd;
                        int weekOfMonth = day / 7;
                        if (day % 7 > 0)
                        {
                            weekOfMonth++;
                        }

                        daysToAdd = (nthdayOfWeek - weekOfMonth) * 7;
                        day += daysToAdd;
                        if (daysToAdd < 0 || day > GetLastDayOfMonth(mon, d.Year))
                        {
                            if (mon == 12)
                            {
                                d = new DateTimeOffset(d.Year, mon - 11, 1, 0, 0, 0, d.Offset).AddYears(1);
                            }
                            else
                            {
                                d = new(d.Year, mon + 1, 1, 0, 0, 0, d.Offset);
                            }

                            continue;
                        }
                        if (daysToAdd > 0 || dayShifted)
                        {
                            d = new(d.Year, mon, day, 0, 0, 0, d.Offset);

                            continue;
                        }
                    }
                    else if (everyNthWeek != 0)
                    {
                        int cDow = (int)d.DayOfWeek + 1;
                        int dow = daysOfWeek.First();

                        st = daysOfWeek.GetViewBetween(cDow, 9999999);
                        if (st.Count > 0)
                        {
                            dow = st.First();
                        }

                        int daysToAdd = 0;
                        if (cDow < dow)
                        {
                            daysToAdd = dow - cDow + 7 * (everyNthWeek - 1);
                        }
                        if (cDow > dow)
                        {
                            daysToAdd = dow + (7 - cDow) + 7 * (everyNthWeek - 1);
                        }


                        if (daysToAdd > 0)
                        {
                            d = new(d.Year, mon, day, 0, 0, 0, d.Offset);
                            d = d.AddDays(daysToAdd);
                            continue;
                        }
                    }
                    else
                    {
                        int cDow = (int)d.DayOfWeek + 1;
                        int dow = daysOfWeek.First();

                        st = daysOfWeek.GetViewBetween(cDow, 9999999);
                        if (st.Count > 0)
                        {
                            dow = st.First();
                        }

                        int daysToAdd = 0;
                        if (cDow < dow)
                        {
                            daysToAdd = dow - cDow;
                        }
                        if (cDow > dow)
                        {
                            daysToAdd = dow + (7 - cDow);
                        }

                        int lDay = GetLastDayOfMonth(mon, d.Year);

                        if (day + daysToAdd > lDay)
                        {

                            if (mon == 12)
                            {
                                d = new DateTimeOffset(d.Year, mon - 11, 1, 0, 0, 0, d.Offset).AddYears(1);
                            }
                            else
                            {
                                d = new(d.Year, mon + 1, 1, 0, 0, 0, d.Offset);
                            }
                            continue;
                        }
                        if (daysToAdd > 0)
                        {
                            d = new(d.Year, mon, day + daysToAdd, 0, 0, 0, d.Offset);
                            continue;
                        }
                    }
                }
                else
                {
                    throw new FormatException("不支持同时指定星期日和月日参数。");
                }

                d = new(d.Year, d.Month, day, d.Hour, d.Minute, d.Second, d.Offset);
                mon = d.Month;
                int year = d.Year;
                t = -1;


                if (year > MaxYear)
                {
                    return null;
                }

                st = months.GetViewBetween(mon, 9999999);
                if (st.Count > 0)
                {
                    t = mon;
                    mon = st.First();
                }
                else
                {
                    mon = months.First();
                    year++;
                }
                if (mon != t)
                {
                    d = new(year, mon, 1, 0, 0, 0, d.Offset);
                    continue;
                }
                d = new(d.Year, mon, d.Day, d.Hour, d.Minute, d.Second, d.Offset);
                year = d.Year;

                st = years.GetViewBetween(year, 9999999);
                if (st.Count > 0)
                {
                    t = year;
                    year = st.First();
                }
                else
                {
                    return null;
                }

                if (year != t)
                {
                    d = new(year, 1, 1, 0, 0, 0, d.Offset);
                    continue;
                }
                var localTime = d.DateTime;
                if (timeZoneInfo.IsInvalidTime(localTime))
                {
                    // 跳到拨快后第一个存在的本地时间，再重新匹配所有 Cron 字段
                    d = FindOutsideTransition(d, 1, timeZoneInfo.IsInvalidTime);
                    firstLocalTime = d.DateTime;
                    continue;
                }

                var offset = timeZoneInfo.IsAmbiguousTime(localTime)
                    ? timeZoneInfo.GetAmbiguousTimeOffsets(localTime).Min()
                    : timeZoneInfo.GetUtcOffset(localTime);
                return new DateTimeOffset(localTime, offset).ToUniversalTime();
            }

        }


        /// <summary>
        /// 沿本地时间向前或向后找到连续时钟切换区间以外的第一个整秒
        /// </summary>
        private static DateTimeOffset FindOutsideTransition(DateTimeOffset time, int direction, Func<DateTime, bool> inTransition)
        {

            while (inTransition(time.AddMinutes(direction).DateTime))
            {
                time = time.AddMinutes(direction);
            }
            do
            {
                time = time.AddSeconds(direction);
            } while (inTransition(time.DateTime));
            return time;

        }



        /// <summary>
        /// Creates the date time without milliseconds.
        /// </summary>
        /// <param name="time">The time.</param>
        /// <returns></returns>
        private static DateTimeOffset CreateDateTimeWithoutMillis(DateTimeOffset time)
        {
            return new DateTimeOffset(time.Year, time.Month, time.Day, time.Hour, time.Minute, time.Second, time.Offset);
        }



        /// <summary>
        /// Advance the calendar to the particular hour paying particular attention
        /// to daylight saving problems.
        /// </summary>
        /// <param name="date">The date.</param>
        /// <param name="hour">The hour.</param>
        /// <returns></returns>
        private static DateTimeOffset SetCalendarHour(DateTimeOffset date, int hour)
        {

            int hourToSet = hour;
            if (hourToSet == 24)
            {
                hourToSet = 0;
            }
            DateTimeOffset d = new(date.Year, date.Month, date.Day, hourToSet, date.Minute, date.Second, date.Millisecond, date.Offset);
            if (hour == 24)
            {
                d = d.AddDays(1);
            }
            return d;
        }



        /// <summary>
        /// Gets the last day of month.
        /// </summary>
        /// <param name="monthNum">The month num.</param>
        /// <param name="year">The year.</param>
        /// <returns></returns>
        private static int GetLastDayOfMonth(int monthNum, int year)
        {
            return DateTime.DaysInMonth(year, monthNum);
        }


        private class ValueSet
        {
            public int theValue;

            public int pos;
        }


        [GeneratedRegex("^L-[0-9]*[W]?", RegexOptions.Compiled)]
        private static partial Regex MyRegex();
    }

}

