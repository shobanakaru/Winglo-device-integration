using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using UniversaLIS.Models;
using UniversaLIS.States;

// TODO: Escape special characters in message fields, remove any delimiter characters within field contents.
namespace UniversaLIS
{

     public class CommFacilitator : IDisposable
     {
          private bool bInterFrame;
          private readonly IPortAdapter ComPort;
          private readonly IPortSettings portSettings;
          internal UniversaLIService service;
          public CountdownTimer ContentTimer { get; set; } = new CountdownTimer(-1);

          public int CurrentFrameCounter { get; set; }

          public Message CurrentMessage { get; set; }

          private string? intermediateFrame;

          public int NumNAK { get; set; }

          public Queue<Message> OutboundInstrumentMessageQueue { get; set; } = new Queue<Message>();

          public CountdownTimer RcvTimer { get; set; }

          public CountdownTimer TransTimer { get; set; }

          private readonly System.Timers.Timer idleTimer = new();

          internal string? receiver_id;
          internal int frameSize;
          internal string? password;

          public CountdownTimer BusyTimer { get; set; } = new CountdownTimer(-1);
          public LisCommState CommState { get; set; }

          internal string GetPortDetails()
          {
               return portSettings.GetPortDetails();
          }
          public void Send(string messageText)
          {
               ComPort.Send(messageText);
          }

          public CommFacilitator(Serial serialSettings, UniversaLIService LIService)
          {
               service = LIService;
               portSettings = serialSettings;
               if (serialSettings.UseLegacyFrameSize)
               {
                    frameSize = 240;
               }
               else
               {
                    frameSize = 63993;
               }
               password = serialSettings.Password;
               // Set the serial port properties and try to open it.
               receiver_id = serialSettings.ReceiverId;
               ComPort = new CommPort(serialSettings, this);
               CommState = new LisCommState(this);
               RcvTimer = new CountdownTimer(-1, ReceiptTimedOut);
               TransTimer = new CountdownTimer(-1, TransactionTimedOut);
               CurrentMessage = NewMessage();
               try
               {
                    // Set the handler for the DataReceived event.
                    ComPort.PortDataReceived += CommPortDataReceived!;
                    ComPort.Open();
                    UniversaLIService.AppendToLog($"Port opened: {serialSettings.Portname}");
                    idleTimer.AutoReset = true;
                    idleTimer.Elapsed += new System.Timers.ElapsedEventHandler(IdleTime);
                    if (serialSettings.AutoSendOrders > 0)
                    {
                         idleTimer.Elapsed += WorklistTimedEvent;
                         idleTimer.Interval = serialSettings.AutoSendOrders;
                    }
                    else
                    {
                         idleTimer.Interval = 10000;
                    }
                    idleTimer.Start();
               }
               catch (FileNotFoundException ex)
               {
                    UniversaLIService.AppendToLog($"Error opening port: {serialSettings.Portname} Not Found!");
                    service.HandleExeption(ex);
               }
               catch (Exception ex)
               {
                    service.HandleExeption(ex);
                    throw;
               }
          }

          public CommFacilitator(Tcp tcpSettings, UniversaLIService LIService)
          {
               service = LIService;
               CommState = new LisCommState(this);
               RcvTimer = new CountdownTimer(-1, ReceiptTimedOut);
               TransTimer = new CountdownTimer(-1, TransactionTimedOut);
               portSettings = tcpSettings;
               if (tcpSettings.UseLegacyFrameSize)
               {
                    frameSize = 240;
               }
               else
               {
                    frameSize = 63993;
               }
               password = tcpSettings.Password;
               try
               {
                    // Set the port properties and try to open it.
                    receiver_id = tcpSettings.ReceiverId;
                    ComPort = new TcpPort(tcpSettings, this);
                    // Set the handler for the DataReceived event.
                    ComPort.PortDataReceived += CommPortDataReceived!;
                    CurrentMessage = NewMessage();
                    ComPort.Open();
                    UniversaLIService.AppendToLog($"Socket opened: {tcpSettings.Socket}");
                    idleTimer.AutoReset = true;
                    idleTimer.Elapsed += new System.Timers.ElapsedEventHandler(IdleTime);
                    if (tcpSettings.AutoSendOrders > 0)
                    {
                         idleTimer.Elapsed += WorklistTimedEvent;
                    }
                    idleTimer.Start();
               }
               catch (Exception ex)
               {
                    service.HandleExeption(ex);
                    throw;
               }
          }
          
          public Message NewMessage()
          {
               return new Message(frameSize,
                                  password,
                                  service.GetYamlSettings()?.ServiceConfig?.LisId,
                                  service.GetYamlSettings()?.ServiceConfig?.Address,
                                  service.GetYamlSettings()?.ServiceConfig?.Phone,
                                  GetPortDetails(),
                                  receiver_id);
          }

          public Message NewMessage(char terminator)
          {
               Message message = NewMessage();
               message.Terminator = terminator;
               return message;
          }

          public void Close()
          {
               try
               {
                    idleTimer.Stop();
                    idleTimer.Dispose();
                    /* Update the request table so that any unsent messages will be sent next time the service runs.
                     */
                    while (OutboundInstrumentMessageQueue.Count > 0)
                    {
                         Message message = OutboundInstrumentMessageQueue.Dequeue();
                         // Send each message's patient records to the RESTLIS API to reset their Pending status.
                         service.SendRestLisRequest(HttpMethod.Post, "/requests/pending", message.Patients);
                    }
                    ComPort.Close();
                    UniversaLIService.AppendToLog($"Port closed: {ComPort.PortName}");
               }
               catch (Exception ex)
               {
                    service.HandleExeption(ex);
                    throw;
               }
          }

          private void CommPortDataReceived(object sender, EventArgs e)
          {
               /* When new data is received, 
                * parse the message line-by-line.
                */
               IPortAdapter port = (IPortAdapter)sender;
               StringBuilder buffer = new();
               try
               {
                    idleTimer.Stop();
                    /* There are a few messages that won't end in a NewLine,
                     * so we have to read one character at a time until we run out of them.
                     */
                    // Read one char at a time until the ReadChar times out.
                    buffer.Append(port.ReadChars());
                    ComPort.AppendToLog($"In: \t{buffer}");
                    UniversaLIService.AppendToLog($"ASTM raw input ({buffer.Length} chars): {NormalizeForServiceLog(buffer.ToString())}");
                    CommState.RcvInput(buffer.ToString());
                    idleTimer.Start();
               }
               catch (Exception ex)
               {
                    service.HandleExeption(ex);
                    throw;
               }
          }

          private void IdleTime(object? o, System.Timers.ElapsedEventArgs elapsedEvent)
          {
               idleTimer.Stop();
               CommState.IdleCheck();
               idleTimer.Start();
          }

          public void ParseMessageLine(string messageLine)
          {
               // Parse each line of the incoming message as it's received.
               // This is done by assembling the CurrentMessage (a MessageBody) with Header, Patient, Order, Result, etc., records.
               // Receiving a Header record triggers instantiation of a new MessageBody.
               // As each subsequent component is received, add it to the CurrentMessage.
               // The message will be processed by the CommPortDataReceived method when the EOT signal is received.
               if (messageLine.Length < 5)
               {
                    UniversaLIService.AppendToLog($"Invalid message: {messageLine}");
                    return;
               }
               UniversaLIService.AppendToLog($"ASTM frame line received: {NormalizeForServiceLog(messageLine)}");
               string recordLine = ExtractRecordLine(messageLine);
               int position = messageLine.IndexOf(Constants.ETB, StringComparison.InvariantCulture);
               if (position > 0)
               {
                    bInterFrame = true;
                    if (intermediateFrame?.Length > 2)
                    {
                         intermediateFrame += messageLine.Substring(2, position);
                    }
                    else
                    {
                         intermediateFrame += messageLine[..position];
                    }
                    return; // Don't process yet; this is an intermediate frame with more to come.
               }
               else
               {
                    if (bInterFrame) // For a continuation of an intermediate frame, trim the frame number and concatenate with previous frame.
                    {
                         intermediateFrame += messageLine.Substring(2, position);
                         messageLine = intermediateFrame;
                         intermediateFrame = "";
                         bInterFrame = false;
                    }
               }
               if (string.IsNullOrWhiteSpace(recordLine))
               {
                    UniversaLIService.AppendToLog("ASTM record parse skipped: empty normalized record line.");
                    return;
               }

               switch (recordLine.Substring(0, 1))
               {
                    case "H": // New message header.
                         UniversaLIService.AppendToLog("ASTM record parsed: Header (H).");
                         CurrentMessage = new Message(recordLine);
                         break;

                    case "P": // Patient record.
                         UniversaLIService.AppendToLog("ASTM record parsed: Patient (P).");
                         CurrentMessage.Patients.Add(new Patient(recordLine));
                         break;

                    case "O": // Order record.
                         UniversaLIService.AppendToLog("ASTM record parsed: Order (O).");
                         if (CurrentMessage.Patients.Count == 0)
                         {
                              UniversaLIService.AppendToLog("Order record received before patient record. Skipping order.");
                              break;
                         }

                         var patient = (Patient)CurrentMessage.Patients[^1];
                         var order = new Order(recordLine, patient);
                         // Keep both base and derived order collections in sync for downstream processing/serialization.
                         patient.Orders.Add(order);
                         ((PatientBase)patient).Orders.Add(order);
                         break;

                    case "R": // Result record.
                         UniversaLIService.AppendToLog("ASTM record parsed: Result (R).");
                         if (CurrentMessage.Patients.Count == 0)
                         {
                              UniversaLIService.AppendToLog("Result record received before patient record. Skipping result.");
                              break;
                         }

                         var resultPatient = (Patient)CurrentMessage.Patients[^1];
                         if (resultPatient.Orders.Count == 0)
                         {
                              UniversaLIService.AppendToLog("Result record received before order record. Skipping result.");
                              break;
                         }

                         var parsedResult = new Result(recordLine);
                         if (string.IsNullOrWhiteSpace(parsedResult.InstrumentID))
                         {
                              var headerInstrument = ExtractInstrumentFromHeader(CurrentMessage);
                              if (!string.IsNullOrWhiteSpace(headerInstrument))
                              {
                                   parsedResult.InstrumentID = headerInstrument;
                                   UniversaLIService.AppendToLog($"Result instrument identifier populated from header: {headerInstrument}");
                              }
                         }

                         resultPatient.Orders[^1].Results.Add(parsedResult);
                         break;

                    case "L": // Terminator record.
                         UniversaLIService.AppendToLog("ASTM record parsed: Terminator (L).");
                         string[] terminatorFields = recordLine.Split('|');
                         string terminatorValue = terminatorFields.Length > 2 ? terminatorFields[2] : "";
                         if (string.IsNullOrWhiteSpace(terminatorValue))
                         {
                              CurrentMessage.Terminator = 'N';
                         }
                         else
                         {
                              CurrentMessage.Terminator = terminatorValue[0];
                         }
                         break;

                    case "Q": // Host Query record.
                         UniversaLIService.AppendToLog("ASTM record parsed: Query (Q).");
                         CurrentMessage.Queries.Add(new Query(recordLine));
                         break;

                    // TODO: Implement Comment and Scientific records.
                    default:
                         break;
               }
          }

          public void ProcessMessage(Message message)
          {
               /* The message is complete. Deal with it. */
               if (message == null)
               {
                    UniversaLIService.AppendToLog("MessageBody is null!");
                    return;
               }
               // First, check to see whether the LIS is sending or receiving the message.
               if (message.Direction == Message.MessageDirection.Outbound)
               {
                    // Message is outgoing. Queue it up to be sent to the instrument.
                    OutboundInstrumentMessageQueue.Enqueue(message);
               }
               else if (message.Direction == Message.MessageDirection.Inbound)
               {
                    ReceiveIncomingMessage(message);
               }
               else
               {
                    // This message is invalid!
                    UniversaLIService.AppendToLog($"Invalid message direction! {message.MessageHeader}");
                    throw new ArgumentException($"Invalid message direction. {message.MessageHeader}");
               }
          }

          private void ReceiveIncomingMessage(Message message)
          {
               // Message is incoming. Add the contents to the appropriate database tables.
               /* For our purposes, there are two primary incoming message types
                * (from the instrument to the LIS):
                * 1. [Q]uery messages, and
                * 2. [P]atient-[O]rder-[R]esult messages.
                */
               if (message.Queries.Count > 0) // This one is a query.
               {
                    UniversaLIService.AppendToLog($"Inbound ASTM query message received. QueryCount={message.Queries.Count}.");
                    foreach (var query in message.Queries)
                    {
                         UniversaLIService.AppendToLog("Processing query.");
                         ProcessQuery(query);
                    }
               }
               else
               {
                    var reportPatients = message.Patients.OfType<Patient>().ToList();
                    var patientCount = reportPatients.Count;
                    var orderCount = reportPatients.Sum(p => p.Orders.Count);
                    var resultCount = reportPatients.Sum(p => p.Orders.Sum(o => o.Results.Count));
                    UniversaLIService.AppendToLog($"Inbound ASTM results message received. PatientCount={patientCount}, OrderCount={orderCount}, ResultCount={resultCount}. Sending to /reports.");
                    service.SendRestLisRequest(HttpMethod.Post, "/reports", reportPatients);
                }
          }

          private static string NormalizeForServiceLog(string input)
          {
               return input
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

          private static string? ExtractInstrumentFromHeader(Message message)
          {
               if (!message.Elements.TryGetValue("Sending systems company name", out var headerValue)
                    || string.IsNullOrWhiteSpace(headerValue))
               {
                    return null;
               }

               var parts = headerValue.Split('^', StringSplitOptions.TrimEntries);
               if (parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[0]) && !string.IsNullOrWhiteSpace(parts[1]))
               {
                    return $"{parts[0]}^{parts[1]}";
               }

               return parts.Length > 0 ? parts[0] : null;
          }

          private static string ExtractRecordLine(string messageLine)
          {
               if (string.IsNullOrWhiteSpace(messageLine))
               {
                    return "";
               }

               string normalized = messageLine;
               if (normalized.StartsWith(Constants.STX, StringComparison.Ordinal) && normalized.Length > 2)
               {
                    normalized = normalized[2..];
               }

               int endIndex = normalized.IndexOf(Constants.ETX, StringComparison.Ordinal);
               if (endIndex < 0)
               {
                    endIndex = normalized.IndexOf(Constants.ETB, StringComparison.Ordinal);
               }
               if (endIndex >= 0)
               {
                    normalized = normalized[..endIndex];
               }

               return normalized.TrimEnd('\r', '\n');
          }

          private void ProcessQuery(Query query)
          {
               // Extract Sample Number from the query string.
               string SampleNumber = query.Elements["Starting Range"].Trim('^');
               string testID = query.Elements["Test ID"];
               // SendPatientOrders for the requested SampleNumber/testID.
               SendPatientOrders(SampleNumber, testID);
          }

          public void ReceiptTimedOut(object? sender, EventArgs e)
          {
               CommState.RcvTimeout();
          }

          private long SendPatientOrders(string SampleNumber, string testID)
          {
               bool isQuery = true;
               string endpoint = "/requests/samples";
               // TODO: Find a way to handle delimited lists of test codes.
               if (testID == "ALL")
               {
                    testID = "%";
               }
               // If no SampleNumber is provided, get all pending orders.
               if (SampleNumber.Length == 0)
               {
                    SampleNumber = "%";
               }
               else
               {
                    endpoint = $"{endpoint}/{SampleNumber}";
               }
               if (SampleNumber == "%")
               {
                    isQuery = false;
               }
               // Query the RESTLIS server for [P]atient and [O]rder records for the sample.
               HttpResponseMessage response = service.SendRestLisRequest(HttpMethod.Get, endpoint, "");
               Stream responseStream = response.Content.ReadAsStream();
               List<PatientRequest> patientRequests = JsonSerializer.Deserialize<List<PatientRequest>>(responseStream) ?? new();
               if (isQuery && patientRequests.Count == 0) {
                    // Reply with a "no information available from last query" message (terminator = "I")
                    UniversaLIService.AppendToLog($"No information available from last query (sample number: {SampleNumber})");
                    Message messageBody = NewMessage('I');
                    ProcessMessage(messageBody);
               }
               Message responseMessage = NewMessage();
               responseMessage.Patients.AddRange(patientRequests);
               if (isQuery)
               {
                    responseMessage.Terminator = 'F';
               }
               else
               {
                    responseMessage.Terminator = 'N';
               }
               ProcessMessage(responseMessage);

               return patientRequests.Count;
          }

          public void TransactionTimedOut(object? sender, EventArgs e)
          {
               CommState.TransTimeout();
          }

          public void WorklistTimedEvent(object? source, System.Timers.ElapsedEventArgs e)
          {
               /* If the outStringQueue is empty, SendPatientOrders for all pending orders
                * and their respective patient records to send them all to the instrument.
                */
               // Stop the timer while any pending requests are sent.
               idleTimer.Stop();
               // Until the program is more stable, only add to the queue when it's empty.
               if (OutboundInstrumentMessageQueue.Count == 0)
               {
                    SendPatientOrders("%", "ALL");
               }
               // Now that all pending requests have been sent, restart the timer.
               idleTimer.Start();
          }

          public void Dispose()
          {
               Close();
               GC.SuppressFinalize(this);
          }
     }
}
