using Engine.Core.Abstraction;
using System.Collections;

namespace Pal3.Presentation
{
    public enum AudioType { UNKNOWN = 0, ACC = 1, AIFF = 2, AUDIOQUEUE = 3, AUDIO_WAV = 4, AUDIO_OGGVORBIS = 5, MPEG = 6, WAV = 7, OGGVORBIS = 8 }

    public class AudioSource : Component, IDisposable
    {
        public AudioClip? clip;
        public bool loop;
        public bool mute;
        public float spatialBlend;
        public float maxDistance = 500f;
        public AudioRolloffMode rolloffMode = AudioRolloffMode.Logarithmic;

        private float _volume = 1f;
        private int _handle;
        private readonly List<int> _oneShots = new();

        public bool isPlaying
        {
            get
            {
                _oneShots.RemoveAll(handle => !UnrealSharp.SharpDemo.UPal3AudioHelper.IsAudioPlaying(handle));
                return (_handle != 0 && UnrealSharp.SharpDemo.UPal3AudioHelper.IsAudioPlaying(_handle)) || _oneShots.Count > 0;
            }
        }

        public float volume
        {
            get => _volume;
            set
            {
                _volume = value;
                if (_handle != 0)
                {
                    UnrealSharp.SharpDemo.UPal3AudioHelper.SetAudioVolume(_handle, value);
                }
            }
        }

        public void Play()
        {
            StopClip();
            if (!enabled || clip?.rawData == null) return;
            _handle = UnrealSharp.SharpDemo.UPal3AudioHelper.PlayAudio(
                clip.rawData, clip.audioType, mute ? 0f : _volume, loop ? -1 : 1);
        }

        public void Stop()
        {
            StopClip();
            foreach (int handle in _oneShots)
            {
                UnrealSharp.SharpDemo.UPal3AudioHelper.StopAudio(handle);
            }
            _oneShots.Clear();
        }

        private void StopClip()
        {
            if (_handle != 0)
            {
                UnrealSharp.SharpDemo.UPal3AudioHelper.StopAudio(_handle);
                _handle = 0;
            }
        }

        public void Pause() { }
        public void UnPause() { }

        public void PlayOneShot(AudioClip oneShotClip, float volumeScale = 1f)
        {
            if (!enabled || oneShotClip?.rawData == null) return;
            _oneShots.RemoveAll(shotHandle => !UnrealSharp.SharpDemo.UPal3AudioHelper.IsAudioPlaying(shotHandle));
            int handle = UnrealSharp.SharpDemo.UPal3AudioHelper.PlayAudio(
                oneShotClip.rawData, oneShotClip.audioType, (mute ? 0f : _volume) * volumeScale, 1);
            if (handle != 0) _oneShots.Add(handle);
        }

        public void Dispose()
        {
            enabled = false;
            Stop();
        }
    }

    public class Rigidbody : Component
    {
        public bool useGravity = true;
        public bool isKinematic;
        public float mass = 1f;
        public Vector3 velocity;
        public Vector3 linearVelocity;
        public Vector3 angularVelocity;
        public RigidbodyConstraints constraints = RigidbodyConstraints.None;
        public void AddForce(Vector3 force, ForceMode mode = ForceMode.Force) { }
        public void AddTorque(Vector3 torque) { }
    }

    [Flags]
    public enum RigidbodyConstraints
    {
        None = 0,
        FreezePositionX = 2,
        FreezePositionY = 4,
        FreezePositionZ = 8,
        FreezeRotationX = 16,
        FreezeRotationY = 32,
        FreezeRotationZ = 64,
        FreezePosition = FreezePositionX | FreezePositionY | FreezePositionZ,
        FreezeRotation = FreezeRotationX | FreezeRotationY | FreezeRotationZ,
        FreezeAll = FreezePosition | FreezeRotation,
    }

    public enum ForceMode { Force = 0, Acceleration = 5, Impulse = 1, VelocityChange = 2 }

}
