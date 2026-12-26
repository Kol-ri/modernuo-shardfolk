// =====================================================================================
//  Shardfolk.Mind / MindQuestions.cs
//
//  A player asks something about the world and one bot answers, in its own manner: which
//  dungeon suits them, how bad a place is, who sells a thing, what it goes for, the news, the
//  time; or about the bot's own goal (MindGoals). The core's BotKnowledge reads the line, picks the bot and knows the facts; the lines
//  are MindTone's. What the bot does not know it says it does not know. A price is what the
//  shops ask, never an offer. A place it names is where "take me there" leads for a while.
// =====================================================================================

using System;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class MindQuestions
{
    // From this many times huntMaxDanger on, a dungeon is deadly and not just too hard; below this part of it, easy.
    private const double Deadly = 1.5;
    private const double Easy = 0.4;

    // Answers since start-up, by BotQuestionKind.
    private static readonly long[] _answered = new long[Enum.GetValues<BotQuestionKind>().Length];

    internal static long Answered(BotQuestionKind kind) => _answered[(int)kind];

    /// <summary>Player speech, after orders and market lines. True if it was a question about the world: it has been answered.</summary>
    public static bool OnSpeech(Mobile speaker, string text)
    {
        if (!MindConfig.Questions || speaker is not PlayerMobile player || BotKnowledge.Ask(player, text, out var brain) is not { } question)
        {
            return false;
        }

        _answered[(int)question.Kind]++;
        BotRequests.Reply(brain, player, text, MindRequests.HoldsGrudge(brain, player) ? MindRequests.Line(brain, MindSay.GetLost) : Answer(brain, player, question));
        return true;
    }

    private static string Answer(BotBrain brain, PlayerMobile player, BotQuestion question) =>
        question.Kind switch
        {
            BotQuestionKind.DungeonForMe => DungeonForMe(brain, player),
            BotQuestionKind.Danger       => Danger(brain, player, question),
            BotQuestionKind.WhoSells     => WhoSells(brain, player, question),
            BotQuestionKind.Price        => Price(brain, question),
            BotQuestionKind.News         => News(brain, player, null, MindSay.NoNews),
            BotQuestionKind.Deaths       => News(brain, player, BotNewsKind.BotDied, MindSay.NoDeaths),
            BotQuestionKind.Goal         => MindGoals.Answer(brain),
            BotQuestionKind.Time         => MindRequests.Line(brain, MindSay.Time, BotKnowledge.Hour ?? BotKnowledge.TimeOfDay),
            _ => BotKnowledge.PeakHour is { } peak
                ? MindRequests.Line(brain, MindSay.Peak, peak)
                : MindRequests.Line(brain, MindSay.PeakUnknown, BotKnowledge.TimeOfDay)
        };

    private static string DungeonForMe(BotBrain brain, PlayerMobile player)
    {
        var dungeons = BotKnowledge.Dungeons(player, player.Map);

        if (dungeons.Count == 0)
        {
            return MindRequests.Line(brain, MindSay.DungeonsUnknown);
        }

        if (BotKnowledge.DungeonFor(player, dungeons) is { } fits)
        {
            return Named(player, fits.Place, MindRequests.Line(brain, MindSay.DungeonFits, fits.Place.Name));
        }

        return MindRequests.Line(brain, dungeons.Exists(d => d.Rated) ? MindSay.DungeonNoneFits : MindSay.DungeonsUnrated);
    }

    private static string Danger(BotBrain brain, PlayerMobile player, BotQuestion question)
    {
        if (question.Place is not { } place)
        {
            return MindRequests.Line(brain, MindSay.NoSuchPlace);
        }

        BotKnowledge.NotePlace(player, place);
        var died = BotKnowledge.DiedLately(place);

        if (place.Kind is not (BotPlaceKind.Dungeon or BotPlaceKind.DungeonInside))
        {
            return died
                ? $"{Capital(place.Name)}? {MindRequests.Line(brain, MindSay.DiedThere)}"
                : MindRequests.Line(brain, MindSay.NoDeathsThere, place.Name);
        }

        var view = BotKnowledge.ViewOf(player, place);
        var limit = BotConfig.HuntMaxDanger;

        var say = !view.Rated ? MindSay.DungeonUnrated :
            view.Ratio >= limit * Deadly ? MindSay.DungeonDeadly :
            view.Ratio >= limit ? MindSay.DungeonHard :
            view.Ratio >= limit * Easy ? MindSay.DungeonEven : MindSay.DungeonEasy;

        var line = MindRequests.Line(brain, say, place.Name);
        return died ? $"{line}. {MindRequests.Line(brain, MindSay.DiedThere)}" : line;
    }

    private static string WhoSells(BotBrain brain, PlayerMobile player, BotQuestion question)
    {
        BotPlace place;
        string goods;

        if (question.Item is { } item)
        {
            goods = BotKnowledge.Many(item);

            if (!BotKnowledge.TryFindSeller(brain, player, item, out place))
            {
                return MindRequests.Line(brain, MindSay.SoldNowhere, null, goods);
            }
        }
        else
        {
            goods = question.Name;

            if (!BotPlaces.TryFind(brain, brain.Body, goods, out place))
            {
                return MindRequests.Line(brain, MindSay.SoldNowhere, null, goods);
            }
        }

        var here = BotPlaces.TownAt(player.Map, player.Location);
        var there = BotPlaces.TownAt(place.Map, place.Location);

        if (here != null && here == there)
        {
            return Named(player, place, MindRequests.Line(brain, MindSay.SoldBy, place.Name, goods));
        }

        // Elsewhere: said first, and where that is, or the player looks for the seller around here.
        var area = there != null ? $"in {there}" : BotPlaces.Near(place.Map, place.Location);
        var seller = area == null ? place.Name : $"{place.Name} {area}";
        var line = MindRequests.Line(brain, MindSay.SoldBy, seller, goods);

        return Named(player, place, here == null ? line : $"{MindRequests.Line(brain, MindSay.NoneInTown, here)}. {line}", area == null);
    }

    private static string Price(BotBrain brain, BotQuestion question)
    {
        if (question.Item is not { } item)
        {
            return MindRequests.Line(brain, MindSay.PriceUnknown, $"a {question.Name}");
        }

        var goods = BotKnowledge.Many(item);

        if (!BotKnowledge.TryGetPrices(item, out var charge, out var pay, out var going))
        {
            return MindRequests.Line(brain, MindSay.PriceUnknown, goods);
        }

        var line = MindRequests.Line(brain, MindSay.PriceShops, goods, $"{charge}");

        if (pay > 0)
        {
            line = $"{line}, {MindRequests.Line(brain, MindSay.PriceShopsPay, null, $"{pay}")}";
        }

        return going is { } folk && folk != charge ? $"{line}. {MindRequests.Line(brain, MindSay.PriceAmongFolk, null, $"{folk}")}" : line;
    }

    private static string News(BotBrain brain, PlayerMobile player, BotNewsKind? only, MindSay none)
    {
        if (BotConfig.Rumours)
        {
            return Rumour(brain, player, only, none);
        }

        if (BotNews.Latest(brain.Body.Map, brain.Body.Location, only, brain.Profile.Serial) is not { } item)
        {
            return MindRequests.Line(brain, none);
        }

        BotKnowledge.NotePlace(player, BotKnowledge.PlaceOf(brain, item));
        return MindRequests.Line(brain, MindSay.News, item.Text);
    }

    // What this bot saw or was told, and how it knows.
    private static string Rumour(BotBrain brain, PlayerMobile player, BotNewsKind? only, MindSay none)
    {
        if (BotRumours.Latest(brain, only) is not { } rumour)
        {
            return MindRequests.Line(brain, none);
        }

        BotKnowledge.NotePlace(player, BotKnowledge.PlaceOf(brain, rumour.Item));
        var text = BotRumours.TextFor(rumour, player);

        return rumour.Tellings == 0 ? MindRequests.Line(brain, MindSay.NewsSeen, text) :
            BotRumours.TellerName(rumour) is { } teller ? MindRequests.Line(brain, MindSay.NewsTold, teller, text) :
            MindRequests.Line(brain, MindSay.News, text);
    }

    // The line, the way there from where the player stands, and the place kept for "take me there".
    private static string Named(PlayerMobile player, BotPlace place, string line, bool landmark = true)
    {
        BotKnowledge.NotePlace(player, place);
        return BotPlaces.Way(place, player.Location, null, landmark) is { } way ? $"{line}. {way}" : line;
    }

    private static string Capital(string name) => $"{char.ToUpperInvariant(name[0])}{name.AsSpan(1)}";

    internal static string StatsLine() =>
        $"Mind: questions answered: dungeon {_answered[0]}, danger {_answered[1]}, who sells {_answered[2]}, price {_answered[3]}, news {_answered[4]}, deaths {_answered[5]}, time {_answered[6]}, busy {_answered[7]}, goal {_answered[8]}";
}
