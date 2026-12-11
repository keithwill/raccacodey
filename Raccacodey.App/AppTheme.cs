using MudBlazor;

namespace Raccacodey.App;

/// <summary>
/// The look of the app: dark only, with warm charcoal grays like a raccoon's fur and an amber accent. Used by every
/// root component, so that they can't drift apart. <c>wwwroot/app.css</c> has the background too, for the moment
/// before Blazor has rendered.
/// </summary>
internal static class AppTheme
{
    public static MudTheme Theme { get; } = new()
    {
        PaletteDark = new PaletteDark
        {
            Background = "#26272b",
            Surface = "#303136",
            BackgroundGray = "#1f2023",
            AppbarBackground = "#303136",
            DrawerBackground = "#303136",
            Divider = "#3d3f45",
            LinesDefault = "#3d3f45",
            TextPrimary = "#e6e3dd",
            TextSecondary = "#a8a59e",
            AppbarText = "#e6e3dd",
            DrawerText = "#e6e3dd",
            // The background of the chosen chat and process, as well as of disabled buttons. Fainter than
            // MudBlazor's, so that the secondary text and the colors of a process's state stay readable on it.
            ActionDisabledBackground = "rgba(255,255,255,0.08)",

            Primary = "#e0a43a",
            PrimaryContrastText = "#1f2023",
            Secondary = "#94a0ad",
            SecondaryContrastText = "#1f2023",

            // Orange rather than MudBlazor's yellow, which is too close to the amber. It is the border of every
            // question, and the badge of a chat that waits for an answer.
            Warning = "#ff8a50",
            WarningContrastText = "#1f2023",
            // Lighter than MudBlazor's, so that it is readable as text on the grays.
            Error = "#ff7a87",
            // Text on these colors is dark, because white on such light colors isn't readable.
            ErrorContrastText = "#1f2023",
            SuccessContrastText = "#1f2023",
            InfoContrastText = "#1f2023",

            // MudBlazor uses the darker shade as the text of an alert, and as the background of a filled button under
            // the mouse. On these grays a darker shade isn't readable as text, so it is lighter here, which also
            // works for the buttons, whose text is dark.
            WarningDarken = "#ffa47a",
            ErrorDarken = "#ff8e99",
            SuccessDarken = "#3fd9a5",
            InfoDarken = "#7dbdff",
        },
    };
}
