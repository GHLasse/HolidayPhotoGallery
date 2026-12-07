using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Tests;

/// <summary>Big tag edits write only the files they change, once each (Lasse 2026-12-01).</summary>
public class WriteQueueTests
{
    private static IndexedPhoto Photo(string name, params string[] tags) =>
        new() { Path = @"C:\Trip\" + name, Folder = @"C:\Trip", Tags = tags };

    private static (string, string, MetadataChanges) Edit(string name, params string[] tags) =>
        (name, @"C:\Trip\" + name, new MetadataChanges { Tags = tags });

    [Fact]
    public void Removing_a_tag_only_changes_the_photos_that_have_it()
    {
        var removed = new[] { "Zoo" };
        var photos = Enumerable.Range(0, 2500).Select(i => i % 40 == 0 ? Photo($"{i}.jpg", "Beach", "Zoo") : Photo($"{i}.jpg", "Beach")).ToList();

        var changing = photos.Select(p => PhotoEdits.WhatChanges(p, new MetadataChanges { Tags = TagList.ApplyBadges(p.Tags, removed, []) }))
                             .Count(c => !c.IsEmpty);

        Assert.Equal(63, changing);
    }

    [Fact]
    public void An_edit_to_what_the_photo_already_has_is_empty()
    {
        var photo = Photo("a.jpg", "Beach", "beach", " ") with { Rating = 3, Caption = null, AutoTags = ["Beach"] };

        var changes = PhotoEdits.WhatChanges(photo, new MetadataChanges { Tags = ["Beach"], AutoTags = ["Beach"], Rating = 3, Caption = "" });

        Assert.True(changes.IsEmpty);
    }

    [Fact]
    public void Only_the_fields_that_differ_are_kept()
    {
        var photo = Photo("a.jpg", "Beach") with { Rating = 3 };

        var changes = PhotoEdits.WhatChanges(photo, new MetadataChanges { Tags = ["Beach"], Rating = 4, Caption = "Sunset" });

        Assert.Null(changes.Tags);
        Assert.Equal(4, changes.Rating);
        Assert.Equal("Sunset", changes.Caption);
    }

    [Fact]
    public void A_new_spelling_is_a_change() =>
        Assert.False(PhotoEdits.WhatChanges(Photo("a.jpg", "beach"), new MetadataChanges { Tags = ["Beach"] }).IsEmpty);

    [Fact]
    public void Several_edits_of_a_waiting_file_become_one_write()
    {
        var queue = new WriteQueue<string, object>();
        var first = new object();
        var second = new object();
        Assert.Equal(2, queue.Add(first, [Edit("a.jpg", "Beach", "Zoo"), Edit("b.jpg", "Zoo")]));
        Assert.Equal(1, queue.Add(second, [Edit("a.jpg", "Beach")]));

        Assert.Equal(2, queue.Count);
        Assert.True(queue.TryTake(out _, out var path, out var changes));
        Assert.Equal(@"C:\Trip\a.jpg", path);
        Assert.Equal(["Beach"], changes.Tags);
        Assert.Equal(second, Assert.Single(queue.Done()).Job); // the first save still has b.jpg to write
        Assert.True(queue.TryTake(out _, out path, out _));
        Assert.Equal(@"C:\Trip\b.jpg", path);

        var finished = queue.Done();

        Assert.Equal([first], finished.Select(f => f.Job));
        Assert.Equal(2, finished[0].Files);
        Assert.False(queue.TryTake(out _, out _, out _));
    }

    [Fact]
    public void The_second_save_is_reported_when_its_files_are_written()
    {
        var queue = new WriteQueue<string, object>();
        var first = new object();
        var second = new object();
        queue.Add(first, [Edit("a.jpg", "Zoo")]);
        queue.Add(second, [Edit("a.jpg"), Edit("c.jpg")]);

        queue.TryTake(out _, out _, out _);
        var afterA = queue.Done("a.jpg is read-only");
        queue.TryTake(out _, out _, out _);
        var afterC = queue.Done();

        Assert.Equal(first, Assert.Single(afterA).Job);
        Assert.Equal(["a.jpg is read-only"], afterA[0].Failures);
        var (job, files, failures) = Assert.Single(afterC);
        Assert.Equal((second, 2), (job, files));
        Assert.Equal(["a.jpg is read-only"], failures);
    }

    [Fact]
    public void A_file_being_written_gets_a_new_write_for_a_later_edit()
    {
        var queue = new WriteQueue<string, object>();
        queue.Add(new object(), [Edit("a.jpg", "Zoo")]);
        queue.TryTake(out _, out _, out _);

        queue.Add(new object(), [Edit("A.JPG", "Beach")]);

        Assert.True(queue.IsWaiting(@"C:\Trip\a.jpg"));
        queue.Done();
        Assert.True(queue.Holds(@"C:\Trip\a.jpg"));
        Assert.True(queue.TryTake(out _, out _, out var changes));
        Assert.Equal(["Beach"], changes.Tags);
        Assert.True(queue.Holds(@"C:\Trip\a.jpg"));
        queue.Done();
        Assert.False(queue.Holds(@"C:\Trip\a.jpg"));
    }

    [Fact]
    public void A_save_that_changes_nothing_is_not_queued()
    {
        var queue = new WriteQueue<string, object>();

        Assert.Equal(0, queue.Add(new object(), [("a.jpg", @"C:\Trip\a.jpg", new MetadataChanges())]));
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void Combine_lets_the_later_edit_win_and_keeps_the_rest()
    {
        var combined = PhotoEdits.Combine(new MetadataChanges { Tags = ["Zoo"], Rating = 2, ShiftCreateDateBy = TimeSpan.FromHours(1) },
                                          new MetadataChanges { Tags = [], Caption = "Lions", ShiftCreateDateBy = TimeSpan.FromHours(2) });

        Assert.Equal([], combined.Tags);
        Assert.Equal(2, combined.Rating);
        Assert.Equal("Lions", combined.Caption);
        Assert.Equal(TimeSpan.FromHours(3), combined.ShiftCreateDateBy);
    }

    [Fact]
    public void Combine_knows_every_field()
    {
        // Every settable field of a later edit must survive the join, so a new field can't be forgotten here.
        var later = new MetadataChanges();
        foreach (var property in typeof(MetadataChanges).GetProperties().Where(p => p.CanWrite))
            property.SetValue(later, SampleValue(property.PropertyType));
        later = later with { RemoveLocation = false };

        var combined = PhotoEdits.Combine(new MetadataChanges(), later);

        foreach (var property in typeof(MetadataChanges).GetProperties().Where(p => p.CanWrite))
            Assert.True(Equals(property.GetValue(later), property.GetValue(combined)), property.Name);
    }

    private static object SampleValue(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t == typeof(bool)) return true;
        if (t == typeof(int)) return 1;
        if (t == typeof(double)) return 1.5;
        if (t == typeof(string)) return "x";
        if (t == typeof(TimeSpan)) return TimeSpan.FromMinutes(5);
        if (t == typeof(DateTime)) return new DateTime(2024, 7, 1);
        if (t.IsValueType) return Activator.CreateInstance(t)!;
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            return Array.CreateInstance(t.GetGenericArguments()[0], 0);
        if (t == typeof(IReadOnlyDictionary<string, string>)) return new Dictionary<string, string>();
        return Activator.CreateInstance(t)!;
    }

    [Fact]
    public void Auto_only_tags_are_found_in_one_pass()
    {
        var auto = TagList.AutoOnly([(["Beach", "Dog"], ["Dog"]), (["dog", "Cat"], ["Dog", "Cat"]), (["Beach"], [])]);

        Assert.Equal(["Cat", "Dog"], auto.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_tag_someone_gave_by_hand_on_one_photo_is_not_auto_only() =>
        Assert.Empty(TagList.AutoOnly([(["Dog"], ["Dog"]), (["Dog"], [])]));

    [Fact]
    public void Flags_and_reject_marks_the_photo_already_has_are_left_out()
    {
        var photo = Photo("a.jpg") with { Flagged = true, Rejected = false };

        Assert.True(PhotoEdits.WhatChanges(photo, new MetadataChanges { Flagged = true, Rejected = false }).IsEmpty);
        Assert.False(PhotoEdits.WhatChanges(photo, new MetadataChanges { Rejected = true }).IsEmpty);
    }

    [Fact]
    public void A_flag_after_a_waiting_reject_replaces_it_and_the_other_way_round()
    {
        var flagAfterReject = PhotoEdits.Combine(new MetadataChanges { Rejected = true }, new MetadataChanges { Flagged = true });
        Assert.Equal((true, null), (flagAfterReject.Flagged, flagAfterReject.Rejected));

        var rejectAfterFlag = PhotoEdits.Combine(new MetadataChanges { Flagged = true }, new MetadataChanges { Rejected = true });
        Assert.Equal((null, true), (rejectAfterFlag.Flagged, rejectAfterFlag.Rejected));

        // Taking a reject off and then flagging keeps both.
        var both = PhotoEdits.Combine(new MetadataChanges { Rejected = false }, new MetadataChanges { Flagged = true });
        Assert.Equal((true, false), (both.Flagged, both.Rejected));
    }

    [Fact]
    public void Files_are_taken_in_groups_and_one_being_written_waits_for_its_turn()
    {
        var queue = new WriteQueue<string, object>();
        var first = new object();
        queue.Add(first, [Edit("a.jpg", "Beach"), Edit("b.jpg", "Beach"), Edit("c.jpg", "Beach")]);

        var group = queue.TakeBatch(2);
        Assert.Equal(["C:\\Trip\\a.jpg", "C:\\Trip\\b.jpg"], group.Select(g => g.Path));
        Assert.True(queue.Holds(@"C:\Trip\a.jpg"));

        // A new edit of a.jpg while it is written waits; c.jpg can go meanwhile.
        var second = new object();
        queue.Add(second, [Edit("a.jpg", "Zoo")]);
        var next = queue.TakeBatch(5);
        Assert.Equal(["C:\\Trip\\c.jpg"], next.Select(g => g.Path));

        Assert.Empty(queue.Done(@"C:\Trip\b.jpg", null));
        Assert.Empty(queue.Done(@"C:\Trip\a.jpg", "a.jpg is read-only"));
        var finished = queue.Done(@"C:\Trip\c.jpg", null);
        Assert.Equal(first, Assert.Single(finished).Job);
        Assert.Equal(["a.jpg is read-only"], finished[0].Failures);

        // Now a.jpg's second edit can be written.
        var last = Assert.Single(queue.TakeBatch(5));
        Assert.Equal(["Zoo"], last.Changes.Tags!);
        Assert.Equal(second, Assert.Single(queue.Done(last.Path, null)).Job);
        Assert.Empty(queue.TakeBatch(5));
    }
}
