using PhotoGallery.Core.Settings;

namespace PhotoGallery.Core.Tests;

public class SettingsCatalogTests
{
    [Fact]
    public void Every_page_is_listed_once_in_the_order_of_the_dialog() =>
        Assert.Equal(Enum.GetValues<SettingsPage>(), SettingsCatalog.Pages.Select(p => p.Page));

    [Fact]
    public void Every_setting_is_on_exactly_one_page() =>
        Assert.Equal(Enum.GetValues<SettingId>(), SettingsCatalog.Settings.Select(s => s.Id).Order());
}
