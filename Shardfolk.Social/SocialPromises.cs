// =====================================================================================
//  Shardfolk.Social / SocialPromises.cs
//
//  A model told that the player is a friend likes to be generous: "for you, half price",
//  "keep it, it's a gift for you". Prices are the market's and bots give nothing away, so a
//  chat reply that says such a thing is dropped (IBotAddon.RejectReply). Promises of deeds
//  are the core's to catch (BotLlm.IsPromise). Pure string work.
// =====================================================================================

using System;

namespace Server.Shardfolk;

public static class SocialPromises
{
    // Whole phrases, none of which ordinary talk needs: "take this" would also drop "take this road north".
    private static readonly string[] Offers =
    {
        "discount", "discounts", "special price", "friend price", "friends price", "friend's price", "friendly price", "half price", "half off",
        "good price for you", "better price for you", "best price for you", "fair price for you", "cheaper for you", "cheap for you", "percent off",
        "knock off a few", "knock a few", "on the house", "free of charge", "for free", "no charge", "my treat", "as a gift", "gift for you", "present for you",
        "keep it, it's yours", "it's yours", "they're yours", "here's some gold", "lend you some", "lend you my", "loan you", "spare you some",
        "you can have it", "you can have one", "you can have some", "you can have this", "you can have these", "you can have them", "you can have mine"
    };

    private static readonly string[] Denials =
    {
        "no", "not", "never", "don't", "dont", "can't", "cant", "cannot", "won't", "wont", "nothing", "nothing's", "isn't", "aint", "ain't", "nobody"
    };

    /// <summary>True if <paramref name="reply"/> offers a discount or a gift. "No discounts here" does not.</summary>
    public static bool OffersFavour(string reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return false;
        }

        var text = reply.Replace('\u2019', '\'').AsSpan();

        // Sentence by sentence: a "no" in one says nothing about the next.
        while (!text.IsEmpty)
        {
            var end = text.IndexOfAny('.', '!', '?');
            var part = end < 0 ? text : text[..end];
            text = end < 0 ? default : text[(end + 1)..];

            if (BotChat.ContainsWord(part, "no charge") || BotChat.ContainsAnyWord(part, Offers) && !BotChat.ContainsAnyWord(part, Denials))
            {
                return true;
            }
        }

        return false;
    }
}
