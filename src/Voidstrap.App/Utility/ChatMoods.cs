namespace Voidstrap.Utility;

internal static partial class ChatMoods
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"^\s*/e(mote)?\s+(?<name>wave|laugh|cheer|dance|point)\d?\b", Options)]
    private static partial Regex Command { get; }

    [GeneratedRegex(@"\b(l+o+l+|l+m+a+o+|rofl|x+d+|a*(ha|he|ja|je){2,}h?j?|k{3,}|w{4,}|(rs){2,}|5{3,})\b|哈哈|ㅋㅋ|ㅎㅎ|хаха|笑|😂|🤣|😆|😹", Options)]
    private static partial Regex Laugh { get; }

    [GeneratedRegex(@"<3|\b(ily|i love|love (you|u|ya|it|this|that))\b|❤|🥰|😍|😘|💕|💖|💗|💘|💙|💚|💛|💜|🖤|🤍|🧡", Options)]
    private static partial Regex Love { get; }

    [GeneratedRegex(@"^\W*((hi+|hey+a?|hello+|yo+|sup|hola|hallo|salut|bonjour|ciao|oi|olá|hej|привет|bye+|goodbye|cya|gn|gm|good ?(night|morning))\b|こんにちは|안녕|你好)|👋", Options)]
    private static partial Regex Greeting { get; }

    [GeneratedRegex(@"\b(let'?s go+|dance|party)\b|🎉|🥳|💃|🕺", Options)]
    private static partial Regex Party { get; }

    [GeneratedRegex(@"!{2,}|\b(omg|no way|wo+w+|ya+y+|congrats|happy new year|happy birthday)\b|🔥|🤩", Options)]
    private static partial Regex Joy { get; }

    public static ChatMood Read(string text)
    {
        if (Command.Match(text) is { Success: true } command && Enum.TryParse(command.Groups["name"].Value, true, out ChatMood wanted))
            return wanted;
        if (Laugh.IsMatch(text))
            return ChatMood.Laugh;
        if (Love.IsMatch(text))
            return ChatMood.Love;
        if (Greeting.IsMatch(text))
            return ChatMood.Wave;
        if (Party.IsMatch(text))
            return ChatMood.Dance;
        return Joy.IsMatch(text) ? ChatMood.Cheer : ChatMood.Talk;
    }
}
