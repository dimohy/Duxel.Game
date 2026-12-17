using Duxel.Game.Content;

namespace Duxel.GameStudio;

/// <summary>Optional desktop capabilities. Merely opening a project never starts a build or a provider.</summary>
public enum StudioFilmAction { Preview, Shot, Movie, Bake, BakeAll, Voice, Score, Mix }

public sealed record StudioFilmOutput(string Revision, string Image, string? Movie, string? Subtitles, int Frame)
{
    public bool UsesProxyPlates { get; init; }
}

public interface IStudioFilmProject : IStudioProject
{
    bool HasFilm { get; }
    bool CanPrepareSound { get; }
    bool CanBake { get; }
    bool CanExport { get; }
    string? ExportProblem => null;
    FilmDocument? FilmPlan { get; }
    string? FilmProblem { get; }
    string[] FilmSources { get; }
    StudioFilmOutput? LastFilm { get; }
    string? FilmProgress { get; }
    void StartFilm(StudioFilmAction action, int frame);
    void CancelFilm();
}
