using System;

namespace ServiceManager.Services
{
    internal sealed class RuntimeNotFoundException : Exception
    {
        public RuntimeNotFoundException(string message) : base(message) { }
        public RuntimeNotFoundException(string message, Exception inner) : base(message, inner) { }
    }
}
