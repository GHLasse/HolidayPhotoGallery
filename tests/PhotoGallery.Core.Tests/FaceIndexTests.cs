using PhotoGallery.Core.ExifTool;
using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Tests;

public sealed class FaceIndexTests : IAsyncLifetime
{
    private ExifToolProcess? _exifTool;
    private readonly TempFolder _photos = new();
    private readonly TempFolder _data = new();
    private PhotoIndex? _index;

    public Task InitializeAsync()
    {
        _exifTool = ExifToolProcess.TryStart();
        _index = new PhotoIndex(Path.Combine(_data.Path, "index.db"));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _index?.Dispose();
        if (_exifTool is not null)
            await _exifTool.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _photos.Dispose();
        _data.Dispose();
    }

    private static float[] Vector(params float[] v)
    {
        var length = MathF.Sqrt(v.Sum(x => x * x));
        return v.Select(x => x / length).ToArray();
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public void An_index_from_before_flags_or_auto_tags_keeps_its_faces(int version)
    {
        var path = Path.Combine(_photos.Path, "a.jpg");
        _index!.Upsert([new IndexedPhoto { Path = path, Folder = _photos.Path }]);
        _index.SaveFaces(path, [new NewFace(new FaceBox(0.1, 0.1, 0.2, 0.2), 0.9f, Vector(1, 0), null)]);
        _index.Dispose();
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_data.Path, "index.db")};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "ALTER TABLE photo_tags DROP COLUMN auto;" +
                              (version == 5 ? "ALTER TABLE photos DROP COLUMN flagged;" : "") + $"PRAGMA user_version = {version};";
            cmd.ExecuteNonQuery();
        }

        _index = new PhotoIndex(Path.Combine(_data.Path, "index.db"));

        Assert.Single(_index.GetFaces(path));
        Assert.False(Assert.Single(_index.Search(new PhotoQuery())).Flagged);
    }

    [Fact]
    public void Unnamed_faces_are_counted_until_they_are_ignored()
    {
        var path = Path.Combine(_photos.Path, "a.jpg");
        _index!.Upsert([new IndexedPhoto { Path = path, Folder = _photos.Path }]);
        Assert.Equal(0, _index.CountUnnamedFaces());

        _index.SaveFaces(path, [new NewFace(new FaceBox(0.1, 0.1, 0.2, 0.2), 0.9f, Vector(1, 0), null),
                                new NewFace(new FaceBox(0.6, 0.1, 0.2, 0.2), 0.9f, Vector(0, 1), null)]);
        Assert.Equal(2, _index.CountUnnamedFaces());

        _index.IgnoreFace(_index.GetFaces(path)[0].Id);
        Assert.Equal(1, _index.CountUnnamedFaces());
    }

    [Fact]
    public void Photos_with_unnamed_faces_can_be_found()
    {
        string Add(string name, params PersonTag[] people)
        {
            var path = Path.Combine(_photos.Path, name + ".jpg");
            _index!.Upsert([new IndexedPhoto { Path = path, Folder = _photos.Path, People = people }]);
            return path;
        }
        NewFace Face(double x) => new(new FaceBox(x, 0.1, 0.1, 0.1), 0.9f, Vector(1, (float)x), null);
        string[] Find(PhotoQuery query) => [.. _index!.Search(query).Select(p => Path.GetFileNameWithoutExtension(p.Path)).Order()];

        var landscape = Add("landscape");                       // looked at, no faces
        var notLooked = Add("not-looked-at");                    // never looked at for faces
        var allNamed = Add("all-named", new PersonTag("Anna", new FaceBox(0.1, 0.1, 0.1, 0.1)));
        var oneUnnamed = Add("one-unnamed", new PersonTag("Anna", new FaceBox(0.1, 0.1, 0.1, 0.1)));
        var stranger = Add("stranger");
        var hidden = Add("hidden");
        var wholePhoto = Add("whole-photo", new PersonTag("Ben", new FaceBox(0, 0, 1, 1)));
        var wholePhotoAndMore = Add("whole-photo-and-more", new PersonTag("Ben", new FaceBox(0, 0, 1, 1)));
        var video = Path.Combine(_photos.Path, "clip.mp4");
        _index!.Upsert([new IndexedPhoto { Path = video, Folder = _photos.Path }]);

        _index.SaveFaces(landscape, []);
        _index.SaveFaces(allNamed, [Face(0.1)]);
        _index.SaveFaces(oneUnnamed, [Face(0.1), Face(0.6)]);
        _index.SaveFaces(stranger, [Face(0.3)]);
        _index.SaveFaces(hidden, [Face(0.3)]);
        _index.IgnoreFace(_index.GetFaces(hidden)[0].Id);
        _index.SaveFaces(wholePhoto, [Face(0.4)]);
        _index.SaveFaces(wholePhotoAndMore, [Face(0.2), Face(0.7)]);

        Assert.Equal(["Anna", null], _index.GetFaces(oneUnnamed).Select(f => f.Person));
        // A person added to the whole photo doesn't name its faces: they still ask "Who is this?".
        Assert.Equal(["one-unnamed", "stranger", "whole-photo", "whole-photo-and-more"], Find(new PhotoQuery { WithUnnamedFaces = true }));
        Assert.Equal(["stranger"], Find(new PhotoQuery { WithUnnamedFaces = true, WithoutPeople = true }));
        // The photos still to look at for faces (not videos), to offer finding them.
        Assert.Equal(["not-looked-at"], Find(new PhotoQuery { NotFaceScanned = true }));
        Assert.DoesNotContain(notLooked, _index.Search(new PhotoQuery { WithUnnamedFaces = true }).Select(p => p.Path));

        // The faces choice under Still to do follows Find people automatically (Lasse, 2026-12-11): with it on,
        // faces still to name; with it off, the photos still to look at for faces.
        var all = new PhotoQuery { Folder = _photos.Path };
        Assert.Equal(["one-unnamed", "stranger", "whole-photo", "whole-photo-and-more"], Find(FacesToDoFilter.Apply(all, on: true, findPeopleAutomatically: true)));
        Assert.Equal(["not-looked-at"], Find(FacesToDoFilter.Apply(all, on: true, findPeopleAutomatically: false)));
        Assert.Equal(Find(all), Find(FacesToDoFilter.Apply(all, on: false, findPeopleAutomatically: false)));
        Assert.NotEqual(FacesToDoFilter.Label(true), FacesToDoFilter.Label(false));
    }

    [Fact]
    public void Hidden_faces_can_be_listed_and_brought_back()
    {
        var path = Path.Combine(_photos.Path, "a.jpg");
        _index!.Upsert([new IndexedPhoto { Path = path, Folder = _photos.Path }]);
        _index.SaveFaces(path, [new NewFace(new FaceBox(0.1, 0.1, 0.2, 0.2), 0.9f, Vector(1, 0), null),
                                new NewFace(new FaceBox(0.4, 0.1, 0.2, 0.2), 0.9f, Vector(0, 1), null),
                                new NewFace(new FaceBox(0.7, 0.1, 0.2, 0.2), 0.9f, Vector(1, 1), null)]);
        Assert.Empty(_index.GetHiddenFaces());

        var faces = _index.GetFaces(path);
        _index.IgnoreFace(faces[0].Id);
        _index.IgnoreFace(faces[2].Id);
        // Newest found first, and only the hidden ones.
        Assert.Equal([faces[2].Id, faces[0].Id], _index.GetHiddenFaces().Select(f => f.Id));
        Assert.All(_index.GetHiddenFaces(), f => Assert.True(f.Ignored));

        _index.IgnoreFace(faces[0].Id, ignored: false);
        Assert.Equal(faces[2].Id, Assert.Single(_index.GetHiddenFaces()).Id);
        Assert.Equal(2, _index.GetAllFaces().Count);
    }

    [ExifToolFact]
    public async Task Found_faces_take_the_names_in_the_file_and_people_can_be_searched()
    {
        var service = new PhotoMetadataService(_exifTool!);
        var indexer = new LibraryIndexer(_index!, service);
        var path = _photos.CopySample(".jpg", "beach");
        var anna = new FaceBox(0.1, 0.1, 0.2, 0.2);
        var stranger = new FaceBox(0.6, 0.1, 0.2, 0.2);
        await service.WriteAsync(path, new MetadataChanges { People = [new("Anna", new FaceBox(0.11, 0.09, 0.2, 0.21))] });
        await indexer.SyncFolderAsync(_photos.Path);

        Assert.True(_index!.SaveFaces(path, [new(anna, 0.9f, Vector(1, 0, 0), [1, 2, 3]), new(stranger, 0.95f, Vector(0, 1, 0), null)]));

        var faces = _index.GetFaces(path);
        Assert.Equal(["Anna", null], faces.Select(f => f.Person));
        Assert.Equal(Vector(1, 0, 0), faces[0].Embedding);
        Assert.Equal([1, 2, 3], faces[0].Thumbnail);
        Assert.Contains(path, _index.GetFaceScanned([path, "other.jpg"]));
        Assert.Equal("Anna", Assert.Single(Assert.Single(_index.Search(new PhotoQuery { Text = "ann" })).People).Name);
        Assert.Equal([("Anna", 1)], _index.GetPeopleCounts());
        Assert.Single(_index.Search(new PhotoQuery { People = ["anna"] }));
        Assert.Empty(_index.Search(new PhotoQuery { People = ["Anna", "Ben"] }));

        // Naming the second face in the file names it in the index once the file is read again.
        var photo = Assert.Single(_index.Search(new PhotoQuery()));
        await service.WriteAsync(path, new MetadataChanges { People = FaceLinks.Name(photo.People, stranger, "Ben") });
        await indexer.RefreshFileAsync(path);
        Assert.Equal(["Anna", "Ben"], _index.GetFaces(path).Select(f => f.Person));

        _index.RejectName(faces[1].Id, "Carl");
        _index.RejectName(faces[1].Id, "Dora");
        _index.IgnoreFace(faces[0].Id);
        Assert.Equal(["Carl", "Dora"], _index.GetFace(faces[1].Id)!.Rejected);
        Assert.Equal(faces[1].Id, Assert.Single(_index.GetAllFaces()).Id);

        _index.ForgetFaces(path);
        Assert.Empty(_index.GetFaces(path));
        Assert.Empty(_index.GetFaceScanned([path]));
    }

    [Fact]
    public void The_latest_face_of_a_person_comes_from_their_newest_photo()
    {
        IndexedPhoto Photo(string name, string date, params PersonTag[] people)
        {
            DateTaken.TryParse(date, out var taken);
            return new IndexedPhoto { Path = Path.Combine(_photos.Path, name), Folder = _photos.Path, DateTaken = taken, People = people };
        }
        var face = new FaceBox(0.1, 0.1, 0.2, 0.2);
        _index!.Upsert([
            Photo("old.jpg", "2020-01-01 10:00:00", new PersonTag("Anna", face)),
            Photo("new.jpg", "2024-01-01 10:00:00", new PersonTag("Anna", face)),
            Photo("newest-whole-photo.jpg", "2025-01-01 10:00:00", new PersonTag("Anna", new FaceBox(0, 0, 1, 1))),
        ]);

        var latest = _index.GetLatestFace("anna");
        Assert.Equal(Path.Combine(_photos.Path, "new.jpg"), latest?.Path);
        Assert.Null(latest?.Thumbnail);

        _index.SaveFaces(latest!.Path, [new NewFace(face, 0.9f, Vector(1, 0), [7, 8])]);
        Assert.Equal([7, 8], _index.GetLatestFace("Anna")?.Thumbnail);
        Assert.Null(_index.GetLatestFace("Ben"));
    }

    [Fact]
    public void Lists_the_photos_not_looked_at_for_faces_newest_first()
    {
        IndexedPhoto Photo(string name) => new() { Path = Path.Combine(_photos.Path, name), Folder = _photos.Path, Orientation = 6 };
        _index!.Upsert([Photo("a.jpg"), Photo("b.jpg"), Photo("c.jpg")]);
        _index.SaveFaces(Path.Combine(_photos.Path, "b.jpg"), []);

        Assert.Equal([(Path.Combine(_photos.Path, "c.jpg"), 6), (Path.Combine(_photos.Path, "a.jpg"), 6)], _index.GetNotFaceScanned(10));
        Assert.Single(_index.GetNotFaceScanned(1));
    }

    [Fact]
    public void The_people_who_were_there_are_suggested_first()
    {
        // The brother looks a little more alike, but the trip's photos are all of Anna and Lasse.
        var matcher = new FaceMatcher([("Brother", Vector(1, 0.6f, 0)), ("Anna", Vector(1, 0, 0.75f)), ("Lasse", Vector(0, 0, 1))]);
        var face = Vector(1, 0.35f, 0.3f);
        Assert.Equal("Brother", matcher.Suggest(face)?.Name);

        var trip = new SuggestionHints([], [], new Dictionary<string, double>(StringComparer.CurrentCultureIgnoreCase) { ["anna"] = 0.8, ["Lasse"] = 0.9 });
        Assert.Equal("Anna", matcher.Suggest(face, null, trip)?.Name);

        // Tagged on the photo without a marked face counts even more; someone on another face is left out.
        var tagged = new SuggestionHints(["Lasse"], ["Anna"], trip.InFolder);
        var ranked = matcher.Rank(face, null, tagged, 5).Select(r => r.Name).ToList();
        Assert.Equal(["Brother", "Lasse"], ranked);
        var lasseAlike = Vector(0.5f, 0.3f, 0.8f);
        Assert.Equal("Anna", matcher.Suggest(lasseAlike)?.Name);
        Assert.Equal("Lasse", matcher.Suggest(lasseAlike, null, tagged)?.Name);

        // A person tagged only in another program (no face to compare) is still offered to pick.
        var other = new SuggestionHints(["Grandma"], [], new Dictionary<string, double>());
        Assert.Contains("Grandma", matcher.Rank(face, null, other, 5).Select(r => r.Name));
        Assert.NotEqual("Grandma", matcher.Suggest(face, null, other)?.Name);
    }

    [Fact]
    public void Counts_the_people_of_a_folder_without_its_subfolders()
    {
        var face = new FaceBox(0.1, 0.1, 0.2, 0.2);
        var trip = Path.Combine(_photos.Path, "Trip");
        IndexedPhoto Photo(string folder, string name, params string[] people) =>
            new() { Path = Path.Combine(folder, name), Folder = folder, People = [.. people.Select(p => new PersonTag(p, face))] };
        _index!.Upsert([
            Photo(trip, "a.jpg", "Anna", "Lasse"),
            Photo(trip, "b.jpg", "Anna"),
            Photo(trip, "c.jpg"),
            Photo(Path.Combine(trip, "Day 2"), "d.jpg", "Brother"),
            Photo(trip + " 2", "e.jpg", "Brother"),
        ]);

        var (people, photos) = _index.GetPeopleInFolder(trip);

        Assert.Equal(2, photos);
        Assert.Equal(2, people["anna"]);
        Assert.Equal(1, people["Lasse"]);
        Assert.False(people.ContainsKey("Brother"));
    }

    [Fact]
    public void A_person_named_on_many_photos_is_recognised_from_the_latest_ones_too()
    {
        // 300 faces of Anna looking one way, then her newest faces looking another way.
        var named = Enumerable.Repeat(("Anna", Vector(1, 0, 0)), 300).Append(("Anna", Vector(0, 0, 1))).ToList();
        Assert.Equal("Anna", new FaceMatcher(named).Suggest(Vector(0, 0.1f, 1))?.Name);
    }

    [Fact]
    public void Suggests_the_most_alike_person_unless_they_were_rejected()
    {
        var matcher = new FaceMatcher([("Anna", Vector(1, 0.1f, 0)), ("Anna", Vector(1, -0.1f, 0)), ("Ben", Vector(0, 1, 0))]);

        Assert.Equal("Anna", matcher.Suggest(Vector(1, 0.05f, 0.1f))?.Name);
        Assert.Equal("Ben", matcher.Suggest(Vector(0.1f, 1, 0))?.Name);
        Assert.Null(matcher.Suggest(Vector(0, 0, 1)));
        Assert.Null(matcher.Suggest(Vector(1, 0.05f, 0.1f), ["anna"]));
    }

    [Fact]
    public void A_group_gets_the_most_likely_person_even_when_not_clearly_alike()
    {
        var matcher = new FaceMatcher([("Anna", Vector(1, 0, 0)), ("Ben", Vector(0, 1, 0))]);
        IReadOnlyList<string> none = [];

        // About 0.3 alike to Anna: below "same person", still offered as "might be".
        var group = new[] { (Vector(0.3f, 0.1f, 0.95f), none), (Vector(0.32f, 0, 0.95f), none) };
        var suggestion = matcher.SuggestForGroup(group);
        Assert.Equal("Anna", suggestion?.Name);
        Assert.True(suggestion!.Similarity < FaceAnalyzer.SamePerson);

        // "Not this person" leaves Anna out; Ben is too unlike, so nobody is offered.
        Assert.Null(matcher.SuggestForGroup(group, ["Anna"]));
        Assert.Null(matcher.SuggestForGroup([(Vector(0, 0, 1), none)]));
    }

    [Fact]
    public void Faces_told_they_are_not_someone_count_against_them_for_the_group()
    {
        var matcher = new FaceMatcher([("Anna", Vector(1, 0.2f, 0)), ("Ben", Vector(1, -0.2f, 0))]);
        IReadOnlyList<string> notAnna = ["anna"];
        IReadOnlyList<string> none = [];

        Assert.Equal("Anna", matcher.SuggestForGroup([(Vector(1, 0.15f, 0), none), (Vector(1, 0.15f, 0), none)])?.Name);
        Assert.Equal("Ben", matcher.SuggestForGroup([(Vector(1, 0.15f, 0), notAnna), (Vector(1, 0.15f, 0), notAnna)])?.Name);
        Assert.Equal(1, matcher.SimilarityTo("ANNA", Vector(1, 0.2f, 0))!.Value, 3);
        Assert.Null(matcher.SimilarityTo("Carl", Vector(1, 0, 0)));
    }

    [Fact]
    public void Rejecting_a_name_for_many_faces_keeps_the_names_rejected_before()
    {
        var path = Path.Combine(_photos.Path, "group.jpg");
        _index!.Upsert([new IndexedPhoto { Path = path, Folder = _photos.Path }]);
        _index.SaveFaces(path, [new NewFace(new FaceBox(0, 0, 0.2, 0.2), 0.9f, Vector(1, 0, 0), null),
                                new NewFace(new FaceBox(0.5, 0, 0.2, 0.2), 0.9f, Vector(0, 1, 0), null)]);
        var faces = _index.GetFaces(path);
        _index.RejectName(faces[0].Id, "Carl");

        _index.RejectName(faces.Select(f => f.Id), "Anna");

        Assert.Equal(["Carl", "Anna"], _index.GetFace(faces[0].Id)!.Rejected);
        Assert.Equal(["Anna"], _index.GetFace(faces[1].Id)!.Rejected);
    }

    [Fact]
    public void Groups_faces_that_look_alike()
    {
        var groups = FaceMatcher.Group([Vector(1, 0, 0), Vector(0, 1, 0), Vector(1, 0.1f, 0), Vector(0, 0, 1), Vector(1, -0.1f, 0.05f)]);
        Assert.Equal([0, 2, 4], groups[0]);
        Assert.Equal(3, groups.Count);
    }

    [Fact]
    public void Naming_a_face_replaces_whoever_was_on_it()
    {
        var face = new FaceBox(0.1, 0.1, 0.2, 0.2);
        PersonTag[] people = [new("Wrong", face), new("Oma", new FaceBox(0, 0, 1, 1)), new("Opa", new FaceBox(0.6, 0.6, 0.2, 0.2))];

        var named = FaceLinks.Name(people, face, "Oma");
        Assert.Equal(["Opa", "Oma"], named.Select(p => p.Name));
        Assert.Equal(["Opa"], FaceLinks.Unname(named, face).Select(p => p.Name));
        Assert.Null(FaceLinks.PersonFor(new FaceBox(0.3, 0.3, 0.1, 0.1), [new("Oma", new FaceBox(0, 0, 1, 1))]));
    }

    [Fact]
    public void Faces_found_twice_on_a_photo_become_one_when_the_index_opens()
    {
        // Lasse, 2026-12-08: a tight and a looser box around the same face were both kept by older scans.
        var path = Path.Combine(_photos.Path, "a.jpg");
        _index!.Upsert([new IndexedPhoto { Path = path, Folder = _photos.Path }]);
        _index.SaveFaces(path, [new NewFace(new FaceBox(0.40, 0.30, 0.10, 0.12), 0.82f, Vector(1, 0), null),
                                new NewFace(new FaceBox(0.37, 0.27, 0.17, 0.20), 0.93f, Vector(1, 0.1f), null),
                                new NewFace(new FaceBox(0.55, 0.30, 0.10, 0.12), 0.90f, Vector(0, 1), null)]);
        var tight = _index.GetFaces(path).Single(f => f.Score < 0.85f);
        _index.RejectName(tight.Id, "Opa");
        _index.Dispose();

        _index = new PhotoIndex(Path.Combine(_data.Path, "index.db"));

        var faces = _index.GetFaces(path);
        Assert.Equal(2, faces.Count);
        var kept = faces.Single(f => f.Box.X < 0.5);
        Assert.Equal(0.93f, kept.Score, 3);
        Assert.Equal(["Opa"], kept.Rejected);
    }

    [Fact]
    public void A_hidden_copy_of_a_face_gives_way_to_the_one_shown()
    {
        var path = Path.Combine(_photos.Path, "a.jpg");
        _index!.Upsert([new IndexedPhoto { Path = path, Folder = _photos.Path }]);
        _index.SaveFaces(path, [new NewFace(new FaceBox(0.40, 0.30, 0.10, 0.12), 0.95f, Vector(1, 0), null),
                                new NewFace(new FaceBox(0.38, 0.28, 0.15, 0.18), 0.85f, Vector(1, 0.1f), null)]);
        _index.IgnoreFace(_index.GetFaces(path).Single(f => f.Score > 0.9f).Id);
        _index.Dispose();

        _index = new PhotoIndex(Path.Combine(_data.Path, "index.db"));

        var face = Assert.Single(_index.GetFaces(path));
        Assert.False(face.Ignored);
        Assert.Equal(0.85f, face.Score, 3);
    }

    [Fact]
    public void Naming_a_face_drops_the_persons_other_box_on_the_photo()
    {
        var face = new FaceBox(0.4, 0.3, 0.1, 0.12);
        // Another program's box of Oma that does not cover this face well enough to be matched.
        PersonTag[] people = [new("Oma", new FaceBox(0.2, 0.6, 0.1, 0.1)), new("Opa", new FaceBox(0.7, 0.3, 0.1, 0.12))];

        var named = FaceLinks.Name(people, face, "oma ");
        Assert.Equal(["Opa", "oma"], named.Select(p => p.Name));

        PersonTag[] twice = [new("Oma", face), new("Oma", new FaceBox(0.2, 0.6, 0.1, 0.1)), new("Opa", new FaceBox(0.7, 0.3, 0.1, 0.12))];
        Assert.Equal(["Opa"], FaceLinks.Unname(twice, face).Select(p => p.Name));
    }

    [Fact]
    public void A_person_can_be_named_on_a_second_face_when_asked_for()
    {
        // Lasse, 2026-12-15: the same person seen again in a mirror.
        var first = new FaceBox(0.1, 0.1, 0.1, 0.12);
        var mirror = new FaceBox(0.7, 0.2, 0.1, 0.12);
        PersonTag[] people = [new("Oma", first), new("Opa", new FaceBox(0.4, 0.5, 0.1, 0.1))];

        // By default the other tag goes (nobody is on a photo twice).
        Assert.Equal(["Opa", "Oma"], FaceLinks.Name(people, mirror, "Oma").Select(p => p.Name));
        Assert.Equal([first], FaceLinks.Name(people, mirror, "Oma", allowSecondFace: true).Where(p => p.Name == "Oma" && p.Box == first).Select(p => p.Box));
        var twice = FaceLinks.Name(people, mirror, "Oma", allowSecondFace: true);
        Assert.Equal(2, twice.Count(p => p.Name == "Oma"));

        // A whole-photo tag of her is still replaced by the face.
        PersonTag[] wholePhoto = [new("Oma", new FaceBox(0, 0, 1, 1))];
        Assert.Single(FaceLinks.Name(wholePhoto, mirror, "Oma", allowSecondFace: true));

        // Taking the name off the mirror face leaves the first one.
        Assert.Equal(["Opa", "Oma"], FaceLinks.Unname(twice, mirror, onlyThisFace: true).Select(p => p.Name).OrderByDescending(n => n));
    }

    [Fact]
    public void Suggestions_still_leave_out_people_on_other_faces()
    {
        var matcher = new FaceMatcher([("Oma", Vector(1, 0, 0))]);
        var hints = new SuggestionHints([], ["Oma"], new Dictionary<string, double>());
        Assert.Null(matcher.Suggest(Vector(1, 0, 0), null, hints));
    }
}
