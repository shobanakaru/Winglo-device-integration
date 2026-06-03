using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace UniversaLIS
{

     internal sealed partial class TcpPort : IPortAdapter, IDisposable
     {
          private const int BUFFER_SIZE = 64000;

          // Please note that UniversaLIS currently supports only one TCP connection per port.
          private readonly TcpListener server;
          private Socket? client;
          private readonly CommFacilitator facilitator;
          private readonly byte[] readBuffer = new byte[BUFFER_SIZE];
          private readonly StringBuilder incomingData = new StringBuilder();
          private readonly string portName;
          private readonly object clientLock = new();
          private readonly bool testMode;
          private readonly string? testInputFile;
          private bool testInputLoaded;
          private readonly Queue<string> testInputSegments = new();
          public TcpPort(Tcp tcpSettings, CommFacilitator facilitator)
          {
               this.facilitator = facilitator;
               int port = tcpSettings.Socket;
               IPAddress localAddr = IPAddress.Parse("0.0.0.0");
               server = new TcpListener(localAddr, port);
               portName = ((IPEndPoint)server.LocalEndpoint).Port.ToString();
               testMode = facilitator.service.GetYamlSettings().ServiceConfig?.TestMode ?? false;
               testInputFile = facilitator.service.GetYamlSettings().ServiceConfig?.TestInputFile;
          }

          string IPortAdapter.PortName
          {
               get => portName;
          }

          public event EventHandler? PortDataReceived;

          private readonly System.Timers.Timer portTimer = new System.Timers.Timer();

          /* This procedure may or may not evolve into something useful. */
          internal void CheckDataReceived()
          {
               if (testMode)
               {
                    PumpTestInputSegment();
                    return;
               }

               bool timedOut = false;
               EnsureClientConnected();
               if (!(client is null) && client.Connected)
               {
                    while (!timedOut)
                    {
                         int bytesReceived = 0;
                         try
                         {
                              bytesReceived = client.Receive(readBuffer);
                              incomingData.Append(Encoding.UTF8.GetString(readBuffer, 0, bytesReceived));

                         }
                         catch (SocketException)
                         {
                              // Most likely a timeout. Ignore it.
                              timedOut = true;
                         }
                         if (bytesReceived == 0)
                         {
                              AppendToLog("TCP client disconnected. Waiting for reconnect.");
                              CloseClientSocket();
                              timedOut = true;
                         }
                    }
                    if (incomingData.Length > 0)
                    {
                         EventHandler? handler = this.PortDataReceived;
                         EventArgs eventArgs = new EventArgs();
                         handler?.Invoke(this, eventArgs);
                    }
               }

          }
          private void CheckDataReceived(Object? source, System.Timers.ElapsedEventArgs e)
          {
               portTimer.Stop();
               CheckDataReceived();
               portTimer.Start();
          }

          void IPortAdapter.Close()
          {
               CloseClientSocket();
               if (!testMode)
               {
                    server.Stop();
               }
          }

          void IPortAdapter.Open()
          {
               if (!testMode)
               {
                    server.Start(1); // Only one instrument connection per port, for simplicity.
                    Console.WriteLine("Waiting for a connection...");
                    AppendToLog($"TCP listener started on port {portName}. Waiting for instrument connection.");
               }
               else
               {
                    AppendToLog($"TCP test mode enabled. Reading ASTM input from file: {testInputFile}");
               }
               portTimer.Interval = 1000;
               portTimer.Elapsed += CheckDataReceived;
               portTimer.AutoReset = true;
               portTimer.Start();
          }

          string IPortAdapter.ReadChars()
          {
               string buffer = incomingData.ToString();
               incomingData.Clear();
               return buffer;
          }
          string IPortAdapter.PortType()
          {
               return "tcp";
          }

          public void AppendToLog(string txt)
          {
               if (!facilitator.service.GetYamlSettings().ServiceConfig?.LoggingEnabled ?? false)
               {
                    return;
               }
               string? publicFolder = Environment.GetEnvironmentVariable("AllUsersProfile");
               var date = DateTime.Now;
               string txtFile = $"{publicFolder}\\UniversaLIS\\Tcp_Logs\\TcpLog-{portName}_{date.Year}-{date.Month.ToString().PadLeft(2, '0')}-{date.Day.ToString().PadLeft(2, '0')}.txt";
               if (!Directory.Exists($"{publicFolder}\\UniversaLIS\\Tcp_Logs\\"))
               {
                    Directory.CreateDirectory($"{publicFolder}\\UniversaLIS\\Tcp_Logs\\");
               }
               string txtWrite = $"{date.ToLocalTime()} \t{txt}\r\n";
               File.AppendAllText(txtFile, txtWrite);
          }

          void IPortAdapter.Send(string messageText)
          {
               if (!(client is null))
               {
                    byte[] sendBytes = Encoding.ASCII.GetBytes(messageText);
                    client.Send(sendBytes);
               }
               else if (testMode)
               {
                    AppendToLog($"Test mode outbound (no TCP client): {messageText}");
               }
               else
               {
                    throw new ArgumentNullException(nameof(messageText));
               }
          }

          public void Dispose()
          {
               ((IPortAdapter)this).Close();
               GC.SuppressFinalize(this);
          }

          private void EnsureClientConnected()
          {
               if (testMode)
               {
                    return;
               }

               lock (clientLock)
               {
                    if (!(client is null) && client.Connected)
                    {
                         return;
                    }

                    if (!server.Pending())
                    {
                         return;
                    }

                    client = server.AcceptSocket();
                    client.ReceiveTimeout = 100;
                    incomingData.Clear();
                    AppendToLog("Connected!");
               }
          }

          private void CloseClientSocket()
          {
               lock (clientLock)
               {
                    if (client is null)
                    {
                         return;
                    }

                    try
                    {
                         client.Close();
                    }
                    catch
                    {
                         // Ignore socket cleanup exceptions during disconnect/reconnect handling.
                    }
                    finally
                    {
                         client = null;
                    }
               }
          }

          private void PumpTestInputSegment()
          {
               if (!testInputLoaded)
               {
                    LoadTestInputFromFile();
               }

               if (testInputSegments.Count == 0)
               {
                    return;
               }

               string nextSegment = testInputSegments.Dequeue();
               incomingData.Append(nextSegment);
               AppendToLog($"Test mode inbound segment ({nextSegment.Length} chars): {EncodeControlTokens(nextSegment)}");

               EventHandler? handler = this.PortDataReceived;
               handler?.Invoke(this, EventArgs.Empty);

               if (testInputSegments.Count == 0)
               {
                    AppendToLog("Test mode input replay complete.");
               }
          }

          private void LoadTestInputFromFile()
          {
               testInputLoaded = true;

               if (string.IsNullOrWhiteSpace(testInputFile))
               {
                    AppendToLog("Test mode enabled but ServiceConfig.TestInputFile is empty.");
                    return;
               }

               string inputPath = testInputFile;
               if (!Path.IsPathRooted(inputPath))
               {
                    inputPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), inputPath));
               }

               if (!File.Exists(inputPath))
               {
                    AppendToLog($"Test mode input file not found: {inputPath}");
                    return;
               }

               string rawText = File.ReadAllText(inputPath);
               if (string.IsNullOrWhiteSpace(rawText))
               {
                    AppendToLog($"Test mode input file is empty: {inputPath}");
                    return;
               }

               var lines = rawText.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
               foreach (var rawLine in lines)
               {
                    string trimmed = rawLine.Trim();
                    if (trimmed.Length == 0)
                    {
                         continue;
                    }

                    testInputSegments.Enqueue(DecodeControlTokens(trimmed));
               }

               AppendToLog($"Test mode loaded ASTM input file: {inputPath}. Segments={testInputSegments.Count}");
          }

          private static string DecodeControlTokens(string text)
          {
               return text
                    .Replace("<STX>", Constants.STX, StringComparison.OrdinalIgnoreCase)
                    .Replace("<ETX>", Constants.ETX, StringComparison.OrdinalIgnoreCase)
                    .Replace("<ETB>", Constants.ETB, StringComparison.OrdinalIgnoreCase)
                    .Replace("<EOT>", Constants.EOT, StringComparison.OrdinalIgnoreCase)
                    .Replace("<ENQ>", Constants.ENQ, StringComparison.OrdinalIgnoreCase)
                    .Replace("<ACK>", Constants.ACK, StringComparison.OrdinalIgnoreCase)
                    .Replace("<NAK>", Constants.NAK, StringComparison.OrdinalIgnoreCase)
                    .Replace("<CR>", Constants.CR, StringComparison.OrdinalIgnoreCase)
                    .Replace("<LF>", Constants.LF, StringComparison.OrdinalIgnoreCase);
          }

          private static string EncodeControlTokens(string text)
          {
               return text
                    .Replace(Constants.STX, "<STX>")
                    .Replace(Constants.ETX, "<ETX>")
                    .Replace(Constants.ETB, "<ETB>")
                    .Replace(Constants.EOT, "<EOT>")
                    .Replace(Constants.ENQ, "<ENQ>")
                    .Replace(Constants.ACK, "<ACK>")
                    .Replace(Constants.NAK, "<NAK>")
                    .Replace(Constants.CR, "<CR>")
                    .Replace(Constants.LF, "<LF>");
          }
     }
}
