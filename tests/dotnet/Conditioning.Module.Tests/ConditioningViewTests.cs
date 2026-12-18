using System.Text;
using System.Windows;
using System.Windows.Controls;
using Conditioning.Module.Controls;
using Conditioning.Module.ViewModels;
using FlyBrain.Learning;
using FlyBrain.Learning.Conditioning;
using FlyBrain.TestSupport;
using Xunit;

namespace Conditioning.Module.Tests;

/// <summary>Task 0011 L5: the module view loads its XAML, lays out and renders both charts (STA thread, no window shown).</summary>
public sealed class ConditioningViewTests
{
    [Fact]
    public void View_LoadsAndRendersTheChartsAfterARun()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var fake = new FakeLearningBrainClient();
                var protocol = ConditioningProtocol.Parse(Encoding.UTF8.GetBytes(fake.ConditioningProtocolJson()), "test.json");
                var viewModel = new ConditioningViewModel(fake, true, fake.Calibration, new LearningOptions(), protocol, null, null);
                viewModel.SetBrainAvailable(true);
                viewModel.RunAllAsync().GetAwaiter().GetResult();
                var view = new ConditioningView(viewModel);
                view.Measure(new Size(1400, 900));
                view.Arrange(new Rect(0, 0, 1400, 900));
                view.UpdateLayout();
                var charts = FindAll<FrameworkElement>(view).Where(e => e is ValenceChart or PrePostChart).ToArray();
                Assert.Equal(2, charts.Length);
                Assert.All(charts, chart => Assert.True(chart.ActualWidth > 100 && chart.ActualHeight > 50));
                Assert.Equal(4, ((PrePostChart)charts.Single(c => c is PrePostChart)).Bars!.Count);
                Assert.NotEmpty(FindAll<DataGrid>(view).Single().Items);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var nested in FindAll<T>(child))
            {
                yield return nested;
            }
        }
    }
}
