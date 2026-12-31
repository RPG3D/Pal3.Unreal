// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Engine.Coroutine
{
    using System;
    using global::Pal3.Presentation;

    public static class CoroutineYieldInstruction
    {
        public static object WaitForSeconds(float seconds) => seconds;
        public static object WaitUntil(Func<bool> predicate) => new PredicateWait(predicate);

        private sealed class PredicateWait(Func<bool> predicate) : CustomYieldInstruction
        {
            public override bool keepWaiting => !predicate();
        }
    }
}

namespace Pal3.Presentation
{
    public abstract class CustomYieldInstruction
    {
        public abstract bool keepWaiting { get; }
    }
}
