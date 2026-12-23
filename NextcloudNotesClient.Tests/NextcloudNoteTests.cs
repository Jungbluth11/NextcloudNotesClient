using NUnit.Framework;

namespace Jungbluth11.NextcloudNotesClient.Tests;

[TestFixture]
public sealed class NextcloudNoteTests
{
    [Test]
    public void ModifiedAtConvertsUnixTimeToDateTimeOffset()
    {
        NextcloudNote note = new() {Modified = 1_700_000_000};
        DateTimeOffset expected = new(2023, 11, 14, 22, 13, 20, TimeSpan.Zero);

        Assert.That(note.ModifiedAt, Is.EqualTo(expected));
    }
}
