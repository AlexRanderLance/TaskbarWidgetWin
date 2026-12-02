using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    public sealed class IpcServer : IDisposable
    {
        private const string PipeName = "TaskbarWidget.Ipc";
        private readonly Dispatcher _dispatcher;
        private readonly Action<string> _onCommand;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();

        public IpcServer(Dispatcher dispatcher, Action<string> onCommand)
        {
            _dispatcher = dispatcher;
            _onCommand = onCommand;
        }

        public void Start()
        {
            Task.Run(LoopAsync);
        }

        private async Task LoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    using (var server = new NamedPipeServerStream(
                               PipeName,
                               PipeDirection.In,
                               4,
                               PipeTransmissionMode.Byte,
                               PipeOptions.Asynchronous))
                    {
                        await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                        using (var reader = new StreamReader(server, Encoding.UTF8))
                        {
                            var line = await reader.ReadLineAsync().ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(line))
                            {
                                var command = line.Trim();
                                _ = _dispatcher.BeginInvoke(new Action(() => _onCommand(command)));
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppPaths.Log("ipc: " + ex.Message);
                    try
                    {
                        await Task.Delay(500, _cts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                        break;
                    }
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
        }
    }

    public static class IpcClient
    {
        public static bool Send(string command)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", "TaskbarWidget.Ipc", PipeDirection.Out))
                {
                    client.Connect(300);
                    using (var writer = new StreamWriter(client, new UTF8Encoding(false)))
                    {
                        writer.WriteLine(command);
                        writer.Flush();
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
