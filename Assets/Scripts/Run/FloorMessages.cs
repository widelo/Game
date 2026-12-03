// What the unseen voice (RunDirector.IntroSender) says in the chat box a moment after every floor is built. It is a
// too-cheerful caretaker that keeps promising the place is safe, and it slips a little more each floor. Floors 1 to
// AuthoredCount get an authored line each, in order; every floor after that cycles through a pool of late-floor
// lines, so floor N always gets the same line and two floors in a row never get the same one.
//
// A line may contain FloorToken, which is replaced by the floor number. Every line must use only PixelFont's glyphs
// (A-Z, 0-9, . , ' ! ? : - _ / and space: no quotes, semicolons, brackets or typographic punctuation) and wrap to at
// most four lines of ChatPrompt.Columns; GameFeelTests checks both. Every floor is built from the same kind of layout
// for now, so no line may promise a different place. The tables never change, so there is nothing to reset when
// domain reload is off.
using System.Collections.Generic;
using System.Globalization;

namespace Game.Run
{
    public static class FloorMessages
    {
        /// <summary>Replaced by the floor number wherever it appears in a line.</summary>
        public const string FloorToken = "{floor}";

        // One line per floor, floor 1 first.
        static readonly string[] Authored =
        {
            RunDirector.IntroMessage,
            "Well done! This floor is just like the last one. The breathing is only the air vents.",
            // Floor 3: a hint about the coming layout change can go here once that feature lands.
            "Lovely work. Everyone down here is so excited to meet you. Please stop running from them.",
            "Quick reminder: screaming is allowed, but it does tend to attract the staff.",
            "Your safety is our top priority. Their dinner is a very close second.",
            "Please ignore any blood. It's mostly from the last guest. You're doing much better!",
            "We told your family you're fine. We'll keep telling them. We're very good at it.",
        };

        // Floors after the authored ones cycle through these in order. Keep at least two, so consecutive floors differ.
        static readonly string[] Pool =
        {
            "Floor {floor}! Nobody has ever made it this far. Well, nobody who left.",
            "Still perfectly safe. We check again every time the screaming stops.",
            "Don't look behind you. It's rude, and it is very close.",
            "If you hear your own voice behind you, keep walking. That's normal here.",
            "Hydrate, stretch, find the keys. Mostly, run.",
            "They've learned your name. Isn't that sweet? Keep going.",
            "Floor {floor}. You're our longest-staying guest. We'd love you to stay forever.",
            "The keys are perfectly safe to touch. Try not to touch anything else.",
            "Good news: they're not hungry anymore. Bad news: that was never why.",
        };

        /// <summary>How many floors have an authored line of their own (floors 1 to AuthoredCount).</summary>
        public static int AuthoredCount => Authored.Length;

        /// <summary>Every authored and pool line, raw (FloorToken not replaced), authored lines first. For tests.</summary>
        public static IEnumerable<string> Templates
        {
            get
            {
                foreach (string line in Authored) yield return line;
                foreach (string line in Pool) yield return line;
            }
        }

        /// <summary>
        /// The line for <paramref name="floor"/> (anything below 1 counts as floor 1), with FloorToken replaced by
        /// the floor number. Called once per floor, so the string it builds is not a per-frame cost.
        /// </summary>
        public static string For(int floor)
        {
            if (floor < 1) floor = 1;
            string template = floor <= Authored.Length
                ? Authored[floor - 1]
                : Pool[(floor - Authored.Length - 1) % Pool.Length];
            return template.Replace(FloorToken, floor.ToString(CultureInfo.InvariantCulture));
        }
    }
}
