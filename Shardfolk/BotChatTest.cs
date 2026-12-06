// =====================================================================================
//  Shardfolk / BotChatTest.cs
//
//  [BotChatTest (GameMaster, only with shardfolk.devCommands): runs BotChat.IsNamed over
//  fixed cases and prints pass/fail for each. The module has no test project; this is its
//  check for the naming rules ("I will go" must not call a bot named Will).
// =====================================================================================

using Server.Commands;

namespace Server.Shardfolk;

public static class BotChatTest
{
    private static readonly (string Text, string Name, bool Expected)[] Cases =
    [
        ("I will go", "Will", false),
        ("Will you sell", "Will", false),
        ("hail will", "Will", true),
        ("Will, ore?", "Will", true),
        ("thanks will", "Will", true),
        ("will?", "Will", true),
        ("I know what I will.", "Will", false),
        ("thanks", "Hank", false),
        ("bob you there", "Bob Ironhand", true),
        ("I will go", "Will Cooper", false),
        ("is Will Cooper here", "Will Cooper", true),
        ("@willow got logs", "Willow", true),
        ("the willow tree", "Willow", false),
    ];

    public static void Register() =>
        CommandSystem.Register("BotChatTest", AccessLevel.GameMaster, BotChatTest_OnCommand);

    [Usage("BotChatTest")]
    [Description("Checks BotChat's bot-name matching against fixed cases. Only with devCommands.")]
    private static void BotChatTest_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var failed = 0;

        foreach (var (text, name, expected) in Cases)
        {
            var actual = BotChat.IsNamed(text, name);

            if (actual == expected)
            {
                BotReply.Send(from, 0x44, $"PASS \"{text}\" {(expected ? "names" : "does not name")} {name}");
            }
            else
            {
                failed++;
                BotReply.Send(from, 0x22, $"FAIL \"{text}\" should {(expected ? "name" : "not name")} {name}");
            }
        }

        BotReply.Send(from, $"BotChatTest: {Cases.Length - failed} of {Cases.Length} passed.");
    }
}
