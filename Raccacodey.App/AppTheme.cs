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

            // MudBlazor uses the darker shade as the background of a filled button under the mouse, and as the text of
            // an alert. These are MudBlazor's own darker shades, so that the buttons get darker under the mouse, and
            // their dark text stays readable on them. A darker shade isn't readable as text on these grays, so
            // app.css gives alerts the lighter shade instead.
            WarningDarken = "#ff742e",
            ErrorDarken = "#ff5263",
            SuccessDarken = "#099a6c",
            InfoDarken = "#0a85ff",
            WarningLighten = "#ffa47a",
            ErrorLighten = "#ff8e99",
            SuccessLighten = "#3fd9a5",
            InfoLighten = "#7dbdff",
        },
    };
}
