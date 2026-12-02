using Visualedizer.Core;

namespace Visualedizer.App;

public sealed partial class MainViewModel
{
    internal void LoadPrototype(StudioProject project)
    {
        output.Update(project);
        playback.Reset();
        Project = project;
        savedDocument = Document(project);
    }
}
