using System.Reflection;
using CommunityToolkit.Maui;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using Canora.Controls;
using Canora.Services;
using Canora.ViewModels;
using Shiny;
using Shiny.Maui.Controls.Images;
using YoutubeExplode;

namespace Canora;

public static class MauiProgram
{

	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.UseMauiCommunityToolkit()
#if WINDOWS
			// Un secondo avvio (Program.cs lo reindirizza qui): la finestra già aperta torna in primo piano.
			.ConfigureLifecycleEvents(events => events.AddWindows(windows => windows.OnAppInstanceActivated((_, _) =>
			{
				if (Application.Current?.Windows.FirstOrDefault() is { } window)
					window.Dispatcher.Dispatch(() =>
					{
						if (window.Handler?.PlatformView is Microsoft.UI.Xaml.Window native
							&& native.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } presenter)
							presenter.Restore();
						Application.Current.ActivateWindow(window);
					});
				// false: true vorrebbe dire "attivazione gestita, niente finestra", e vale anche per quella del primo avvio.
				return false;
			})))
#endif
#if ANDROID
			.UseShiny()
#endif
			// true = foreground service: riproduzione in background, notifica e controlli in lockscreen.
			.UseMauiCommunityToolkitMediaElement(isAndroidForegroundServiceEnabled: true)
			// IImageService di ShinyImage: copertine in cache su memoria e disco, condivise con ArtworkColor.
			.UseShinyControls()
			// Crash, errori (SentrySdk.CaptureException nei catch) e log (SentrySdk.Logger) su Sentry.
			.UseSentry(options =>
			{
				// Messo nell'assembly dal csproj; vuoto (build senza SENTRY_DSN) spegne Sentry.
				options.Dsn = typeof(MauiProgram).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
					.FirstOrDefault(a => a.Key == "SentryDsn")?.Value ?? "";
#if LOCAL_BUILD
				// Senza, l'SDK scrive «production» anche qui, e su Sentry gli errori delle prove si confondono con quelli
				// delle release (vedi LOCAL_BUILD nel csproj).
				options.Environment = "development";
				options.TracesSampleRate = 1.0;
#else
				options.TracesSampleRate = 0.1;
#endif
				options.EnableLogs = true;
				// Ogni ILogger delle librerie arriva a Sentry due volte, come evento (da Error in su) e come log: un filtro per
				// ciascuno. builder.Logging.AddFilter non basta: vince la regola che UseSentry mette per i suoi provider.
				// MediaManager (MediaElement) scrive lo stesso errore che dà a MediaFailed, già segnalato dal player; con
				// un'eccezione resta, perché porta lo stack.
				options.SetBeforeSend((e, _) => IsFontNoise(e.Message?.Formatted) || e is { Logger: "MediaManager", Exception: null } ? null : e);
				options.SetBeforeSendLog(log => IsFontNoise(log.Message) ? null : log);
			})
			.ConfigureFonts(fonts =>
			{
				// Montserrat sostituisce Gotham (proprietario) del Figma; Poppins è quello del design.
				fonts.AddFont("Montserrat-Regular.ttf", "MontserratRegular");
				fonts.AddFont("Montserrat-Medium.ttf", "MontserratMedium");
				fonts.AddFont("Montserrat-Bold.ttf", "MontserratBold");
				fonts.AddFont("Poppins-Medium.ttf", "PoppinsMedium");
				fonts.AddFont("Poppins-SemiBold.ttf", "PoppinsSemiBold");
				fonts.AddFont("Poppins-Bold.ttf", "PoppinsBold");
			});

		Tint.Register();
#if ANDROID
		// La barra di ricerca del design è un rettangolo bianco pieno: niente sottolineatura dell'EditText.
		Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("NoUnderline", (handler, _) => handler.PlatformView.Background = null);
		// Confermato un campo dalla tastiera (Invio, Cerca, Avanti…) la tastiera si chiude, a meno che ci sia un altro campo
		// in cui passare. Android la chiude da sé solo con "Fine"; l'handler di MAUI (Completed, ReturnCommand) resta, questo
		// si aggiunge dopo.
		Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("HideKeyboardOnDone", (handler, _) =>
			handler.PlatformView.EditorAction += (_, _) =>
			{
				if (handler.PlatformView.FocusSearch(Android.Views.FocusSearchDirection.Forward) is not Android.Widget.EditText)
					MainActivity.HideKeyboard(handler.PlatformView);
			});
#elif WINDOWS
		// Lo stesso per il TextBox di WinUI: niente sfondo proprio (a riposo, al passaggio del mouse e col focus) né linea
		// d'accento: lo sfondo è quello del contenitore (gli stati visivi leggono queste risorse, non le proprietà).
		Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("NoUnderline", (handler, _) =>
		{
			var transparent = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
			var resources = handler.PlatformView.Resources;
			resources["TextControlBackground"] = transparent;
			resources["TextControlBackgroundPointerOver"] = transparent;
			resources["TextControlBackgroundFocused"] = transparent;
			resources["TextControlBorderThemeThicknessFocused"] = new Microsoft.UI.Xaml.Thickness(0);
			handler.PlatformView.BorderThickness = new Microsoft.UI.Xaml.Thickness(0);
		});
		// I caroselli orizzontali (album, singoli, chip) in WinUI scorrono solo col touch: col mouse si trascinano (vedi
		// MouseDrag), e ci sono la barra (sottile, si allarga al passaggio) e Shift+rotella. La rotella semplice resta alla
		// pagina verticale, come nei browser.
		Microsoft.Maui.Handlers.ScrollViewHandler.Mapper.AppendToMapping(nameof(IScrollView.HorizontalScrollBarVisibility), (handler, view) =>
		{
			if (view.Orientation == ScrollOrientation.Horizontal)
				handler.PlatformView.HorizontalScrollBarVisibility = Microsoft.UI.Xaml.Controls.ScrollBarVisibility.Auto;
		});
		// Il ScrollViewer marca Handled lo Shift+rotella senza scorrere: serve handledEventsToo.
		Microsoft.Maui.Handlers.ScrollViewHandler.Mapper.AppendToMapping(nameof(IScrollView.Orientation), (handler, view) =>
		{
			handler.PlatformView.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent, ShiftWheel);
			if (view.Orientation == ScrollOrientation.Horizontal)
				handler.PlatformView.AddHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent, ShiftWheel, true);
		});
#elif MACCATALYST
		// Lo stesso per l'UITextField: niente bordo arrotondato suo, lo sfondo è quello del contenitore.
		Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("NoUnderline", (handler, _) =>
			handler.PlatformView.BorderStyle = UIKit.UITextBorderStyle.None);
#endif

		// Tutto singleton: una sola pagina radice che vive quanto l'app, e un solo player.
		builder.Services.AddSingleton(_ => new YoutubeClient(new HttpClient(new SkipStreamProbes())));
		builder.Services.AddSingleton<AppDatabase>();
		builder.Services.AddSingleton<LibraryStore>();
		builder.Services.AddSingleton<PodcastStore>();
		builder.Services.AddSingleton<PlayerState>();
		builder.Services.AddSingleton<PodcastService>();
		builder.Services.AddSingleton<CatalogService>();
		builder.Services.AddSingleton<LyricsService>();
		// Sostituisce quello di UseShinyControls (registrato con TryAdd): stesse opzioni e downloader, senza progress.
		builder.Services.AddSingleton<IImageService>(sp => new QuietImageService(
			new ImageService(sp.GetRequiredService<ImageOptions>(), sp.GetRequiredService<IImageDownloader>(), sp.GetService<TimeProvider>())));
		builder.Services.AddSingleton<PlayerViewModel>();
		builder.Services.AddSingleton<CatalogViewModel>();
		builder.Services.AddSingleton<SearchViewModel>();
		builder.Services.AddSingleton<PodcastsViewModel>();
		builder.Services.AddSingleton<LibraryViewModel>();
		builder.Services.AddSingleton<MainPage>();
#if ANDROID
		// Generato da Shiny.AppFunctions: le funzioni per l'assistente vocale (Platforms/Android/AssistantFunctions.cs).
		builder.Services.AddAppFunctions();
#endif

#if DEBUG
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}

	// MAUI cerca i font di sistema anche fra i file dell'app e ogni volta scrive un errore, ma le icone si vedono: era
	// quasi tutto quello che arrivava su Sentry. Corretto in MAUI 11.0.20: da togliere passando a quella.
	static bool IsFontNoise(string? message) => message?.Contains("Segoe Fluent Icons", StringComparison.Ordinal) == true;

#if WINDOWS
	static readonly Microsoft.UI.Xaml.Input.PointerEventHandler ShiftWheel = (sender, e) =>
	{
		var properties = e.GetCurrentPoint(null).Properties;
		if (!e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift) || properties.IsHorizontalMouseWheel)
			return;
		var scroller = (Microsoft.UI.Xaml.Controls.ScrollViewer)sender;
		scroller.ChangeView(scroller.HorizontalOffset - properties.MouseWheelDelta, null, null);
		e.Handled = true;
	};
#endif
}
