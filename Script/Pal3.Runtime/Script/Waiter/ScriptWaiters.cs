// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Script.Waiter
{
    /// <summary>
    /// Waiter to stop script runner from executing next command
    /// until condition is met.
    /// </summary>
    public interface IScriptRunnerWaiter
    {
        /// <summary>
        /// Should script keep waiting?
        /// </summary>
        /// <param name="deltaTime">Game time past since last check</param>
        /// <returns>True if script runner should keep waiting</returns>
        public bool ShouldWait(float deltaTime = 0f);
    }

    public sealed class WaitUntilCanceled : IScriptRunnerWaiter
    {
        private bool _shouldWait = true;

        public void CancelWait()
        {
            _shouldWait = false;
        }

        public bool ShouldWait(float deltaTime = 0)
        {
            return _shouldWait;
        }
    }

    public sealed class WaitUntilTime : IScriptRunnerWaiter
    {
        private float _totalTimeInSec;

        public WaitUntilTime(float totalTimeInSec)
        {
            _totalTimeInSec = totalTimeInSec;
        }

        public bool ShouldWait(float deltaTime = 0)
        {
            _totalTimeInSec -= deltaTime;

            // Prevent overflow
            if (_totalTimeInSec < 0)
            {
                _totalTimeInSec = -1f;
            }

            return _totalTimeInSec > 0;
        }
    }
}
