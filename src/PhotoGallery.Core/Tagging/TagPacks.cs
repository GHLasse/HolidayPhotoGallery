using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Tagging;

/// <summary>
/// Ready-made tag lists for auto-tagging, one per interest (Lasse, 2026-12-01: "If I do a lot of animal
/// photography or more landscape or people, family, buildings, events"). A pack is added to the user's
/// tag list in Settings and can be taken out again; the list stays theirs to edit. Pack tags sit in a tag
/// tree like "Animals/Elephant", so the photo gets the tree and the model looks for the last part (see
/// <see cref="AutoTags.Prompt"/>). Each tag is given in English and German, in the same order, so a list
/// made from the starter list and packs can follow when the tag language is switched.
/// </summary>
public static class TagPacks
{
    public sealed class Pack(string key, string name, (string En, string De)[] tags)
    {
        /// <summary>Stable name for settings and tests, e.g. "animals".</summary>
        public string Key { get; } = key;

        /// <summary>The English name; the app shows it translated.</summary>
        public string Name { get; } = name;

        internal (string En, string De)[] Pairs { get; } = tags;

        /// <summary>The pack's tags in the tag language ("de" or "en").</summary>
        public IReadOnlyList<string> Tags(string language) =>
            Pairs.Select(p => language == "de" ? p.De : p.En).ToList();
    }

    public static IReadOnlyList<Pack> All { get; } =
    [
        new("animals", "Animals",
        [
            ("Animals/Dog", "Tiere/Hund"), ("Animals/Cat", "Tiere/Katze"), ("Animals/Horse", "Tiere/Pferd"),
            ("Animals/Cow", "Tiere/Kuh"), ("Animals/Sheep", "Tiere/Schaf"), ("Animals/Goat", "Tiere/Ziege"),
            ("Animals/Pig", "Tiere/Schwein"), ("Animals/Donkey", "Tiere/Esel"), ("Animals/Elephant", "Tiere/Elefant"),
            ("Animals/Lion", "Tiere/Löwe"), ("Animals/Tiger", "Tiere/Tiger"), ("Animals/Leopard", "Tiere/Leopard"),
            ("Animals/Giraffe", "Tiere/Giraffe"), ("Animals/Zebra", "Tiere/Zebra"), ("Animals/Rhino", "Tiere/Nashorn"),
            ("Animals/Hippo", "Tiere/Nilpferd"), ("Animals/Monkey", "Tiere/Affe"), ("Animals/Bear", "Tiere/Bär"),
            ("Animals/Deer", "Tiere/Hirsch"), ("Animals/Fox", "Tiere/Fuchs"), ("Animals/Rabbit", "Tiere/Hase"),
            ("Animals/Squirrel", "Tiere/Eichhörnchen"), ("Animals/Kangaroo", "Tiere/Känguru"), ("Animals/Camel", "Tiere/Kamel"),
            ("Animals/Dolphin", "Tiere/Delfin"), ("Animals/Whale", "Tiere/Wal"), ("Animals/Seal", "Tiere/Robbe"),
            ("Animals/Fish", "Tiere/Fisch"), ("Animals/Turtle", "Tiere/Schildkröte"), ("Animals/Snake", "Tiere/Schlange"),
            ("Animals/Lizard", "Tiere/Eidechse"), ("Animals/Frog", "Tiere/Frosch"), ("Animals/Butterfly", "Tiere/Schmetterling"),
            ("Animals/Insect", "Tiere/Insekt"),
            ("Animals/Birds", "Tiere/Vögel"), ("Animals/Birds/Eagle", "Tiere/Vögel/Adler"), ("Animals/Birds/Owl", "Tiere/Vögel/Eule"),
            ("Animals/Birds/Parrot", "Tiere/Vögel/Papagei"), ("Animals/Birds/Penguin", "Tiere/Vögel/Pinguin"),
            ("Animals/Birds/Flamingo", "Tiere/Vögel/Flamingo"), ("Animals/Birds/Swan", "Tiere/Vögel/Schwan"),
            ("Animals/Birds/Duck", "Tiere/Vögel/Ente"), ("Animals/Birds/Seagull", "Tiere/Vögel/Möwe"),
            ("Animals/Birds/Heron", "Tiere/Vögel/Reiher"), ("Animals/Birds/Stork", "Tiere/Vögel/Storch"),
        ]),
        new("landscape", "Landscape and nature",
        [
            ("Landscape/Mountains", "Landschaft/Berge"), ("Landscape/Valley", "Landschaft/Tal"), ("Landscape/Hills", "Landschaft/Hügel"),
            ("Landscape/Forest", "Landschaft/Wald"), ("Landscape/Meadow", "Landschaft/Wiese"), ("Landscape/Fields", "Landschaft/Felder"),
            ("Landscape/Lake", "Landschaft/See"), ("Landscape/River", "Landschaft/Fluss"), ("Landscape/Waterfall", "Landschaft/Wasserfall"),
            ("Landscape/Beach", "Landschaft/Strand"), ("Landscape/Coast", "Landschaft/Küste"), ("Landscape/Cliffs", "Landschaft/Klippen"),
            ("Landscape/Sea", "Landschaft/Meer"), ("Landscape/Island", "Landschaft/Insel"), ("Landscape/Desert", "Landschaft/Wüste"),
            ("Landscape/Canyon", "Landschaft/Schlucht"), ("Landscape/Glacier", "Landschaft/Gletscher"), ("Landscape/Volcano", "Landschaft/Vulkan"),
            ("Landscape/Cave", "Landschaft/Höhle"), ("Landscape/Snow", "Landschaft/Schnee"), ("Landscape/Sunrise", "Landschaft/Sonnenaufgang"),
            ("Landscape/Sunset", "Landschaft/Sonnenuntergang"), ("Landscape/Rainbow", "Landschaft/Regenbogen"), ("Landscape/Clouds", "Landschaft/Wolken"),
            ("Landscape/Starry sky", "Landschaft/Sternenhimmel"), ("Landscape/Flowers", "Landschaft/Blumen"), ("Landscape/Trees", "Landschaft/Bäume"),
        ]),
        new("people", "People",
        [
            ("People/Portrait", "Menschen/Porträt"), ("People/Group photo", "Menschen/Gruppenfoto"), ("People/Selfie", "Menschen/Selfie"),
            ("People/Couple", "Menschen/Paar"), ("People/Friends", "Menschen/Freunde"), ("People/Man", "Menschen/Mann"),
            ("People/Woman", "Menschen/Frau"), ("People/Teenager", "Menschen/Jugendlicher"), ("People/Elderly person", "Menschen/Älterer Mensch"),
            ("People/Crowd", "Menschen/Menschenmenge"), ("People/Smiling face", "Menschen/Lächelndes Gesicht"),
        ]),
        new("family", "Family",
        [
            ("Family/Family photo", "Familie/Familienfoto"), ("Family/Baby", "Familie/Baby"), ("Family/Toddler", "Familie/Kleinkind"),
            ("Family/Child", "Familie/Kind"), ("Family/Children playing", "Familie/Spielende Kinder"),
            ("Family/Parent with child", "Familie/Eltern mit Kind"), ("Family/Grandparents", "Familie/Großeltern"),
            ("Family/Siblings", "Familie/Geschwister"), ("Family/Family meal", "Familie/Familienessen"),
            ("Family/Playground", "Familie/Spielplatz"), ("Family/First day of school", "Familie/Einschulung"),
            ("Family/Toys", "Familie/Spielzeug"),
        ]),
        new("buildings", "Buildings",
        [
            ("Buildings/House", "Gebäude/Haus"), ("Buildings/Skyscraper", "Gebäude/Hochhaus"), ("Buildings/Church", "Gebäude/Kirche"),
            ("Buildings/Cathedral", "Gebäude/Kathedrale"), ("Buildings/Mosque", "Gebäude/Moschee"), ("Buildings/Temple", "Gebäude/Tempel"),
            ("Buildings/Castle", "Gebäude/Burg"), ("Buildings/Palace", "Gebäude/Schloss"), ("Buildings/Ruins", "Gebäude/Ruine"),
            ("Buildings/Tower", "Gebäude/Turm"), ("Buildings/Lighthouse", "Gebäude/Leuchtturm"), ("Buildings/Bridge", "Gebäude/Brücke"),
            ("Buildings/Monument", "Gebäude/Denkmal"), ("Buildings/Museum", "Gebäude/Museum"), ("Buildings/Old town", "Gebäude/Altstadt"),
            ("Buildings/Farmhouse", "Gebäude/Bauernhaus"), ("Buildings/Windmill", "Gebäude/Windmühle"), ("Buildings/Hut", "Gebäude/Hütte"),
            ("Buildings/Stadium", "Gebäude/Stadion"), ("Buildings/Train station", "Gebäude/Bahnhof"),
        ]),
        new("events", "Events and celebrations",
        [
            ("Events/Birthday", "Feste/Geburtstag"), ("Events/Birthday cake", "Feste/Geburtstagskuchen"), ("Events/Wedding", "Feste/Hochzeit"),
            ("Events/Party", "Feste/Party"), ("Events/Christmas", "Feste/Weihnachten"), ("Events/Christmas tree", "Feste/Weihnachtsbaum"),
            ("Events/Easter", "Feste/Ostern"), ("Events/New Year’s Eve", "Feste/Silvester"), ("Events/Fireworks", "Feste/Feuerwerk"),
            ("Events/Concert", "Feste/Konzert"), ("Events/Festival", "Feste/Festival"), ("Events/Carnival", "Feste/Karneval"),
            ("Events/Parade", "Feste/Umzug"), ("Events/Graduation", "Feste/Abschlussfeier"), ("Events/Christening", "Feste/Taufe"),
            ("Events/Christmas market", "Feste/Weihnachtsmarkt"),
        ]),
        new("food", "Food and drink",
        [
            ("Food/Breakfast", "Essen/Frühstück"), ("Food/Cake", "Essen/Kuchen"), ("Food/Ice cream", "Essen/Eiscreme"),
            ("Food/Pizza", "Essen/Pizza"), ("Food/Pasta", "Essen/Nudeln"), ("Food/Seafood", "Essen/Meeresfrüchte"),
            ("Food/Sushi", "Essen/Sushi"), ("Food/Burger", "Essen/Burger"), ("Food/Salad", "Essen/Salat"),
            ("Food/Fruit", "Essen/Obst"), ("Food/Vegetables", "Essen/Gemüse"), ("Food/Bread", "Essen/Brot"),
            ("Food/Barbecue", "Essen/Grillen"), ("Food/Coffee", "Essen/Kaffee"), ("Food/Wine", "Essen/Wein"),
            ("Food/Beer", "Essen/Bier"), ("Food/Cocktail", "Essen/Cocktail"),
        ]),
        new("transport", "Travel and transport",
        [
            ("Transport/Car", "Verkehr/Autos"), ("Transport/Bus", "Verkehr/Bus"), ("Transport/Train", "Verkehr/Zug"),
            ("Transport/Tram", "Verkehr/Straßenbahn"), ("Transport/Airplane", "Verkehr/Flugzeug"), ("Transport/Airport", "Verkehr/Flughafen"),
            ("Transport/Boat", "Verkehr/Boot"), ("Transport/Ship", "Verkehr/Schiff"), ("Transport/Ferry", "Verkehr/Fähre"),
            ("Transport/Sailing boat", "Verkehr/Segelboot"), ("Transport/Bicycle", "Verkehr/Fahrrad"), ("Transport/Motorcycle", "Verkehr/Motorrad"),
            ("Transport/Camper van", "Verkehr/Wohnmobil"), ("Transport/Helicopter", "Verkehr/Hubschrauber"), ("Transport/Cable car", "Verkehr/Seilbahn"),
            ("Transport/Hotel", "Verkehr/Hotel"), ("Transport/Tent", "Verkehr/Zelt"), ("Transport/Suitcase", "Verkehr/Koffer"),
        ]),
        new("sports", "Sports and outdoors",
        [
            ("Sports/Swimming", "Sport/Schwimmen"), ("Sports/Hiking", "Sport/Wandern"), ("Sports/Skiing", "Sport/Skifahren"),
            ("Sports/Cycling", "Sport/Radfahren"), ("Sports/Running", "Sport/Laufen"), ("Sports/Football", "Sport/Fußball"),
            ("Sports/Tennis", "Sport/Tennis"), ("Sports/Surfing", "Sport/Surfen"), ("Sports/Diving", "Sport/Tauchen"),
            ("Sports/Climbing", "Sport/Klettern"), ("Sports/Kayaking", "Sport/Kajak"), ("Sports/Sailing", "Sport/Segeln"),
            ("Sports/Golf", "Sport/Golf"), ("Sports/Horse riding", "Sport/Reiten"), ("Sports/Yoga", "Sport/Yoga"),
            ("Sports/Camping", "Sport/Camping"),
        ]),
    ];

    /// <summary>Whether every tag of the pack is in the list.</summary>
    public static bool IsIn(IReadOnlyList<string> list, Pack pack, string language)
    {
        var have = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
        return pack.Tags(language).All(have.Contains);
    }

    /// <summary>
    /// The list with the pack's tags added. A plain tag that names the same thing, like "dog" from the starter
    /// list, becomes the pack's tree tag ("Animals/Dog") in its place: two labels with the same word would
    /// split the model's vote and both might miss the threshold. A pack tag whose word is already in another
    /// tree is left out for the same reason.
    /// </summary>
    public static IReadOnlyList<string> Add(IReadOnlyList<string> list, Pack pack, string language)
    {
        var result = list.ToList();
        foreach (var tag in pack.Tags(language))
        {
            var leaf = TagTree.Leaf(tag);
            var also = SameWord.GetValueOrDefault(leaf, leaf);
            var same = result.FindIndex(t => TagTree.Leaf(t) is var l
                && (string.Equals(l, leaf, StringComparison.OrdinalIgnoreCase) || string.Equals(l, also, StringComparison.OrdinalIgnoreCase)));
            if (same < 0)
                result.Add(tag);
            else if (!TagTree.IsPath(result[same]))
                result[same] = tag;
        }
        return TagList.Normalize(result);
    }

    /// <summary>Pack words whose starter list tag is spelt differently ("Birds" stands for the starter list's "bird").</summary>
    private static readonly Dictionary<string, string> SameWord = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Birds"] = "bird",
        ["Vögel"] = "Vogel",
    };

    /// <summary>The list without the pack's tags.</summary>
    public static IReadOnlyList<string> Remove(IReadOnlyList<string> list, Pack pack, string language)
    {
        var drop = new HashSet<string>(pack.Tags(language), StringComparer.OrdinalIgnoreCase);
        return list.Where(t => !drop.Contains(t)).ToList();
    }

    /// <summary>
    /// The list in the other tag language, when every tag in it comes from the starter list or a pack; null when
    /// the user typed tags of their own, which can't be translated.
    /// </summary>
    public static IReadOnlyList<string>? Translate(IReadOnlyList<string> list, string from, string to)
    {
        if (from == to)
            return list;
        var known = Known();
        var result = new List<string>();
        foreach (var tag in list)
        {
            var pair = known.FirstOrDefault(p => string.Equals(from == "de" ? p.De : p.En, tag, StringComparison.OrdinalIgnoreCase));
            if (pair == default)
                return null;
            result.Add(to == "de" ? pair.De : pair.En);
        }
        return TagList.Normalize(result);
    }

    private static List<(string En, string De)> Known()
    {
        var en = AutoTags.StarterList("en");
        var de = AutoTags.StarterList("de");
        return en.Zip(de).Concat(All.SelectMany(p => p.Pairs)).ToList();
    }
}
