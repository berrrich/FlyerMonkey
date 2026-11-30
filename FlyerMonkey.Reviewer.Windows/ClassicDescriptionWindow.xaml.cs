using System.Windows;
using System.Windows.Controls;
using FlyerMonkey.Reviewer.Windows.Models;
using FlyerMonkey.Reviewer.Windows.Services;

namespace FlyerMonkey.Reviewer.Windows;

public partial class ClassicDescriptionWindow : Window
{
    private readonly ExtractedProduct _product;
    private ClassicDescriptionWindow(ExtractedProduct product, string description)
    {
        _product = product;
        InitializeComponent();
        ProductFacts.Text = string.Join(" · ", new[] { product.ProductName, product.Brand, product.Variant, product.PackSizeText }
            .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase));
        DescriptionBox.Text = description;
        Loaded += (_, _) => DescriptionBox.Focus();
    }

    public static string? Request(Window owner, ExtractedProduct product, string? description = null)
    {
        var initial = description ?? "";
        if (ProductImageService.HasVisualDescription(product, initial))
            return initial;
        var window = new ClassicDescriptionWindow(product, initial) { Owner = owner };
        ReviewerTheme.Apply(window, ReviewerTheme.ChoiceFor(owner));
        return window.ShowDialog() == true ? window.DescriptionBox.Text.Trim() : null;
    }

    private void DescriptionChanged(object sender, TextChangedEventArgs e)
    {
        if (ContinueButton != null)
            ContinueButton.IsEnabled = ProductImageService.HasVisualDescription(_product, DescriptionBox.Text);
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (ProductImageService.HasVisualDescription(_product, DescriptionBox.Text))
            DialogResult = true;
    }
}
