using Recyclr.Models;
using Recyclr.Services;

namespace Recyclr.ViewModels;

/// <summary>One row on the Deletion events page.</summary>
public sealed class DeletionEventRow(DeletionEvent e)
{
    public DeletionEvent Event { get; } = e;
    public Person Person => Event.Person;

    public string Title => $"{Format.Count(Event.Items.Count, "item")} from {Event.FolderName}";

    public string DetailText
    {
        get
        {
            var minutes = (Event.End - Event.Start).TotalMinutes;
            var span = minutes < 1 ? "under a minute" : $"{Math.Ceiling(minutes):0} minutes";
            var files = Event.Items.Count(i => !i.IsFolder);
            var folders = Event.Items.Count - files;
            var what = folders == 0 ? $"{Format.Count(files, "file")}" : $"{Format.Count(files, "file")}, {Format.Count(folders, "folder")}";
            return $"{Event.Person.Name}  ·  over {span}  ·  {what}  ·  {Format.Bytes(Event.Items.Sum(i => i.SizeBytes))}";
        }
    }

    public string WhenText => MainViewModel.When(Event.Start, capitalize: true);
    public string RangeText => $"{Event.Start:h:mm tt} – {Event.End:h:mm tt}";
}
