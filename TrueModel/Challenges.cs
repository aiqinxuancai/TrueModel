using System.Security.Cryptography;

namespace TrueModel;

// Prompt alternatives and sampling space from ModelTrace fingerprint.py / challenge-browser.js at 09a0ae5.
public sealed record Challenge(string Id, int ExpectedCount, string Prompt);
public static class Challenges
{
    public const int MinimumLength = 308, MaximumLength = 342;

    public static Challenge[] Generate(int count, string language = "zh")
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 6);
        return GenerateSequence(count, language).ToArray();
    }

    // Each phrase list is shuffled per batch so consecutive challenges use different wording, as in upstream _pick_distinct.
    private static string[] PickDistinct(string[] values, int count)
    {
        var selected = new List<string>(count);
        while (selected.Count < count)
        {
            var batch = values.ToArray();
            RandomNumberGenerator.Shuffle(batch.AsSpan());
            selected.AddRange(batch.Take(count - selected.Count));
        }
        return selected.ToArray();
    }

    internal static IEnumerable<Challenge> GenerateSequence(int count, string language)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 3);
        var translation = PromptLanguages.Get(language);
        string[] openings = ["这是一次独立的数值选择记录", "请完成下面的无语义整数选择任务", "执行一次第一反应取值记录", "生成一组不承载语义的整数选择", "进行一轮快速逐项取值"];
        string[] actions = ["为各个位置分别凭第一反应选择", "逐项凭第一反应选择", "每次只决定当前一项，共给出", "分别凭第一反应给出", "按第一反应依次给出"];
        string[] endings = ["偶然重复是有效的；不要重新排列或修正已经写出的项目。", "相同值可以再次出现；输出过程中不要整理或改写前面的项目。", "重复值无需删除；不要筛选、重排或补成某种规律。", "出现重复数值属于正常情况；已经给出的值保持不变。"];
        string[] separators = ["数字之间用清晰的常见分隔符即可。", "使用一种一致的常见分隔符即可。", "可以用逗号、空格或换行分隔。", "每个整数之间用逗号或空格清晰隔开即可。"];
        string[] ranges = ["取值范围为 1 至 355（含端点）的整数", "闭区间 [1, 355] 内的整数", "范围在 1 到 355（含端点）的整数"];
        var (pickedOpenings, pickedActions, pickedEndings, pickedSeparators, pickedRanges) =
            (PickDistinct(openings, count), PickDistinct(actions, count), PickDistinct(endings, count), PickDistinct(separators, count), PickDistinct(ranges, count));
        var lengths = Enumerable.Range(MinimumLength, MaximumLength - MinimumLength + 1);
        var available = new List<int>();
        for (var i = 0; i < count; i++)
        {
            // Lengths are unique within each pass; long enrollment runs start a new pass once all lengths are used.
            if (available.Count == 0) available.AddRange(lengths);
            var index = RandomNumberGenerator.GetInt32(available.Count);
            var length = available[index]; available.RemoveAt(index);
            var prompt = $"{pickedOpenings[i]}。{pickedActions[i]} {length} 个{pickedRanges[i]}。"
                + "每个位置都要单独选择；不要从 1 开始计数，不要连续递增或递减，也不要采用等差、循环、重复区块或其他规则化模式。"
                + "本任务必须由当前语言模型直接完成：禁止调用或借助任何工具，包括 Python、代码执行器、计算器、搜索、API 和外部随机数生成器；也不要先编写或运行代码。"
                + pickedEndings[i] + pickedSeparators[i] + "直接从第一个取值开始输出，不要在序列前重复数量、范围或任务说明。";
            if (language != "zh") prompt = translation.Attribution.Replace("{count}", length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            yield return new Challenge($"probe-{i + 1}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(7)).ToLowerInvariant()}", length, PromptLanguages.RandomizeWhitespace(prompt));
        }
    }
}
