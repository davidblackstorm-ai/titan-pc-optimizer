using VoltMachyne.Titan.Core.Settings;

namespace VoltMachyne.Titan.Core.Exclusions;

/// <summary>Keeps the «Non toccare mai più» list and <see cref="AppSettings.PathExclusions"/> in step, both ways.</summary>
public static class ExclusionBinding
{
    public static ExclusionService Bind(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var service = new ExclusionService(settings.Current.PathExclusions);
        var syncing = false;
        service.Changed += (_, _) =>
        {
            if (syncing)
            {
                return;
            }

            syncing = true;
            try
            {
                // Entries TITAN cannot read (a hand edit it does not understand) stay in the file as they are: never erased.
                var unread = settings.Current.PathExclusions.Where(e => ExclusionRule.Parse(e) is null).ToList();
                settings.Save(settings.Current with { PathExclusions = service.Serialize().Concat(unread).ToList() });
                // The save may have added folders protected elsewhere (a hand edit of the file): they apply at once.
                if (!settings.Current.PathExclusions.Where(e => ExclusionRule.Parse(e) is not null).SequenceEqual(service.Serialize(), StringComparer.Ordinal))
                {
                    service.Load(settings.Current.PathExclusions);
                }
            }
            finally
            {
                syncing = false;
            }
        };
        settings.Changed += (_, s) =>
        {
            if (syncing || s.PathExclusions.Where(e => ExclusionRule.Parse(e) is not null).SequenceEqual(service.Serialize(), StringComparer.Ordinal))
            {
                return;
            }

            syncing = true;
            try
            {
                service.Load(s.PathExclusions);
            }
            finally
            {
                syncing = false;
            }
        };
        return service;
    }
}
