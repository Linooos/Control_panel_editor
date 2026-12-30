using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using WinControlBar.App.Services;

namespace WinControlBar.App.Views;

/// <summary>About page: application identity, source repository, license and attribution.</summary>
public sealed partial class AboutPage : Page
{
    public const string RepositoryUrl = "https://github.com/Linooos/Control_panel_editor";
    public const string LicenseUrl = RepositoryUrl + "/blob/main/LICENSE";
    public const string AuthorName = "Linooos";

    public AboutPage()
    {
        InitializeComponent();
        Loaded += AboutPage_Loaded;
        Unloaded += AboutPage_Unloaded;
    }

    private void AboutPage_Loaded(object sender, RoutedEventArgs e)
    {
        Loc.LanguageChanged += OnLanguageChanged;
        LoadAppIcon();
        ApplyLanguage();
    }

    private void AboutPage_Unloaded(object sender, RoutedEventArgs e)
    {
        Loc.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged() => DispatcherQueue.TryEnqueue(ApplyLanguage);

    private void LoadAppIcon()
    {
        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "WinControlBar.ico");
            if (File.Exists(iconPath))
            {
                AboutAppIcon.Source = new BitmapImage(new Uri(iconPath));
                AboutAppIcon.Visibility = Visibility.Visible;
                AboutFallbackIcon.Visibility = Visibility.Collapsed;
                return;
            }
        }
        catch
        {
            // Keep the glyph fallback when the optional icon cannot be loaded.
        }
        AboutAppIcon.Visibility = Visibility.Collapsed;
        AboutFallbackIcon.Visibility = Visibility.Visible;
    }

    private void ApplyLanguage()
    {
        AboutPageTitleText.Text = Loc.T("about_title");
        AboutAppNameText.Text = Loc.T("about_app_name");
        AboutTaglineText.Text = Loc.T("about_tagline");
        AboutVersionText.Text = string.Format(Loc.T("about_version_fmt"), AppVersion.Display);
        AboutAuthorText.Text = Loc.T("about_author");
        AboutSourceTitleText.Text = Loc.T("about_source_title");
        AboutSourceDescText.Text = Loc.T("about_source_desc");
        AboutSourceUrlText.Text = RepositoryUrl;
        AboutSourceLink.NavigateUri = new Uri(RepositoryUrl);
        AboutLicenseTitleText.Text = Loc.T("about_license_title");
        AboutLicenseBodyText.Text = Loc.T("about_license_body");
        AboutLicenseLink.Content = Loc.T("about_license_link");
        AboutLicenseLink.NavigateUri = new Uri(LicenseUrl);
        AboutReferencesTitleText.Text = Loc.T("about_references_title");
        AboutReferencesLinkText.Text = Loc.T("about_references_repo");
        AboutReferencesUrlText.Text = RepositoryUrl;
        AboutReferencesLink.NavigateUri = new Uri(RepositoryUrl);
        AutomationProperties.SetName(AboutSourceLink, Loc.T("about_source_title") + ": " + RepositoryUrl);
        AutomationProperties.SetName(AboutLicenseLink, Loc.T("about_license_link"));
        AutomationProperties.SetName(AboutReferencesLink, Loc.T("about_references_title") + ": " + RepositoryUrl);
    }
}
