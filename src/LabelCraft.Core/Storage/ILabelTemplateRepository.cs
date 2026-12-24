using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Models;

namespace LabelCraft.Core.Storage
{
    public interface ILabelTemplateRepository
    {
        Task<LoadedTemplate> LoadAsync(string filePath, CancellationToken ct = default);
        Task SaveTemplateAsync(string filePath, LoadedTemplate loaded, byte[]? previewPng = null, CancellationToken ct = default);
        Task SaveRuntimeStateAtomicAsync(string filePath, TemplateRuntimeState state, CancellationToken ct = default);
    }
}
