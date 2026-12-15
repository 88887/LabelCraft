using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AutoLabel.Sdk
{
    public interface IAutoLabelClient : IDisposable
    {
        Task<IReadOnlyList<TemplateFieldInfo>> GetTemplateFieldsAsync(
            string templatePath,
            CancellationToken ct = default);

        Task<SdkPrintResult> PrintAsync(
            SdkPrintRequest request,
            Action<IReadOnlyList<PrintedLabelValues>>? onLabelBatchResolved = null,
            CancellationToken ct = default);

        Task<SdkPreviewResult> RenderPreviewAsync(
            SdkPreviewRequest request,
            CancellationToken ct = default);
    }
}
