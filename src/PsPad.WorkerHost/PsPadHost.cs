using System;
using System.Globalization;
using System.Management.Automation.Host;

namespace PsPad.WorkerHost
{
    internal sealed class PsPadHost : PSHost
    {
        private readonly Guid _instanceId = Guid.NewGuid();
        private readonly PsPadHostUI _ui;
        private readonly Action _exitRequested;

        public PsPadHost(PsPadHostUI ui, Action exitRequested)
        {
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));
            _exitRequested = exitRequested ?? (() => { });
        }

        public override CultureInfo CurrentCulture => CultureInfo.CurrentCulture;

        public override CultureInfo CurrentUICulture => CultureInfo.CurrentUICulture;

        public override Guid InstanceId => _instanceId;

        public override string Name => "PsPadHost";

        public override PSHostUserInterface UI => _ui;

        public override Version Version => new Version(1, 0, 0, 0);

        public override void EnterNestedPrompt() { }

        public override void ExitNestedPrompt() { }

        public override void NotifyBeginApplication() { }

        public override void NotifyEndApplication() { }

        public override void SetShouldExit(int exitCode)
        {
            _exitRequested();
        }
    }
}
