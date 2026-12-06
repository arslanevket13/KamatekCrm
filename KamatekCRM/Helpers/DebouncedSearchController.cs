using System;
using System.Threading;
using System.Threading.Tasks;

namespace KamatekCrm.Helpers
{
    /// <summary>
    /// 220ms debounce + önceki aramayı otomatik iptal eden CancellationToken yöneticisi.
    /// 500.000+ kayıtlı arama kutularında yarış durumunu ve gereksiz DB yükünü sıfırlar.
    /// </summary>
    public sealed class DebouncedSearchController : IDisposable
    {
        private readonly int _delayMs;
        private CancellationTokenSource? _cts;

        public DebouncedSearchController(int delayMs = 220)
        {
            _delayMs = Math.Max(50, delayMs);
        }

        public async Task TriggerAsync(Func<CancellationToken, Task> searchAction)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            try
            {
                await Task.Delay(_delayMs, token);
                if (token.IsCancellationRequested) return;
                await searchAction(token);
            }
            catch (OperationCanceledException)
            {
                // Yeni tuş vuruşu geldiğinde önceki sorgu temiz şekilde iptal edilir.
            }
        }

        public void Dispose()
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }
    }
}
