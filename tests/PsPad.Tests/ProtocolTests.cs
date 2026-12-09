using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PsPad.Protocol;

namespace PsPad.Tests
{
    public class ProtocolTests
    {
        [Fact]
        public void JsonCodec_RoundTripsDtosAndEscapesNewlines()
        {
            var req = new ExecuteRequest
            {
                Script = "line1\r\nline2\nline3",
                WorkingDirectory = @"C:\Temp",
                ConsoleWidth = 140,
                IsConsoleCommand = true
            };

            var json = JsonCodec.Serialize(req);
            Assert.DoesNotContain("\r", json);
            Assert.DoesNotContain("\n", json);

            var decoded = JsonCodec.Deserialize<ExecuteRequest>(json);
            Assert.NotNull(decoded);
            Assert.Equal(req.Script, decoded!.Script);
            Assert.Equal(@"C:\Temp", decoded.WorkingDirectory);
            Assert.Equal(140, decoded.ConsoleWidth);
            Assert.True(decoded.IsConsoleCommand);
        }

        [Fact]
        public void JsonCodec_HandlesNullAndWhitespaceInputs()
        {
            Assert.Equal("null", JsonCodec.Serialize<ExecuteRequest?>(null));
            Assert.Null(JsonCodec.Deserialize<ExecuteRequest>(null));
            Assert.Null(JsonCodec.Deserialize<ExecuteRequest>("   "));
            Assert.Null(JsonCodec.Deserialize<ExecuteRequest>("null"));
        }

        [Fact]
        public void JsonCodec_RoundTripsComplexPayloads()
        {
            var detail = new GetCommandDetailResponse
            {
                Name = "Get-ChildItem",
                ModuleName = "Microsoft.PowerShell.Management",
                Synopsis = "Gets items in a location.",
                Syntax = "Get-ChildItem [-Path <String[]>]",
                Parameters = new List<CommandParameterDto>
                {
                    new CommandParameterDto
                    {
                        Name = "Path",
                        TypeName = "String[]",
                        IsMandatory = false,
                        ParameterSetName = "Items"
                    }
                }
            };

            var roundTripped = JsonCodec.Deserialize<GetCommandDetailResponse>(JsonCodec.Serialize(detail));
            Assert.NotNull(roundTripped);
            Assert.Equal("Get-ChildItem", roundTripped!.Name);
            var param = Assert.Single(roundTripped.Parameters);
            Assert.Equal("Path", param.Name);
            Assert.Equal("Items", param.ParameterSetName);

            var choice = new PromptChoiceDto { Label = "&Yes", HelpMessage = "Continue" };
            var rtChoice = JsonCodec.Deserialize<PromptChoiceDto>(JsonCodec.Serialize(choice));
            Assert.Equal("&Yes", rtChoice!.Label);
            Assert.Equal("Continue", rtChoice.HelpMessage);

            var size = JsonCodec.Deserialize<SetSizeRequest>(JsonCodec.Serialize(new SetSizeRequest { Width = 132, Height = 45 }));
            Assert.Equal(132, size!.Width);
            Assert.Equal(45, size.Height);

            var detailReq = JsonCodec.Deserialize<GetCommandDetailRequest>(JsonCodec.Serialize(new GetCommandDetailRequest { Name = "Get-Item" }));
            Assert.Equal("Get-Item", detailReq!.Name);
        }

        [Fact]
        public async Task PipeJsonTransport_SendsAndReceivesAllEnvelopeKinds()
        {
            using var writeMs = new MemoryStream();
            using var sender = new PipeJsonTransport(writeMs);

            await sender.SendRequestAsync("r1", RpcMethods.Execute, new ExecuteRequest { Script = "Get-Date" });
            await sender.SendResponseAsync("r1", RpcMethods.Execute, new ExecuteAckResponse { Accepted = true });
            await sender.SendErrorResponseAsync("r2", RpcMethods.Format, "Boom");
            await sender.SendEventAsync(RpcMethods.Output, new OutputEvent { Stream = "output", Text = "hi", AppendNewLine = true });

            var data = writeMs.ToArray();
            sender.Dispose();
            // Sending after Dispose is a safe no-op
            await sender.SendEventAsync(RpcMethods.Output, new OutputEvent { Text = "ignored" });

            using var readMs = new MemoryStream(data);
            using var receiver = new PipeJsonTransport(readMs);

            var e1 = await receiver.ReadEnvelopeAsync(CancellationToken.None);
            Assert.NotNull(e1);
            Assert.Equal("request", e1!.Kind);
            Assert.Equal("r1", e1.Id);
            Assert.Equal(RpcMethods.Execute, e1.Method);

            var e2 = await receiver.ReadEnvelopeAsync(CancellationToken.None);
            Assert.Equal("response", e2!.Kind);
            Assert.True(JsonCodec.Deserialize<ExecuteAckResponse>(e2.PayloadJson)!.Accepted);

            var e3 = await receiver.ReadEnvelopeAsync(CancellationToken.None);
            Assert.Equal("response", e3!.Kind);
            Assert.Equal("Boom", e3.Error);

            var e4 = await receiver.ReadEnvelopeAsync(CancellationToken.None);
            Assert.Equal("event", e4!.Kind);
            Assert.Equal("hi", JsonCodec.Deserialize<OutputEvent>(e4.PayloadJson)!.Text);

            var eof = await receiver.ReadEnvelopeAsync(CancellationToken.None);
            Assert.Null(eof);
        }

        [Fact]
        public async Task PipeJsonTransport_SkipsBlankLinesAndReturnsNullWhenCancelled()
        {
            var bytes = Encoding.UTF8.GetBytes("\n   \n" + JsonCodec.Serialize(new RpcEnvelope { Kind = "event", Method = "ready" }) + "\n");
            using var ms = new MemoryStream(bytes);
            using var transport = new PipeJsonTransport(ms);

            var env = await transport.ReadEnvelopeAsync(CancellationToken.None);
            Assert.NotNull(env);
            Assert.Equal("ready", env!.Method);

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Null(await transport.ReadEnvelopeAsync(cts.Token));
        }
    }
}
