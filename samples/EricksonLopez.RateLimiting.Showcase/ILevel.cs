// Copyright © Erickson Lopez. MIT License.
using System.Threading.Tasks;

namespace EricksonLopez.RateLimiting.Showcase;

public interface ILevel
{
    int LevelNumber { get; }
    string Title { get; }
    Task RunAsync();
}
