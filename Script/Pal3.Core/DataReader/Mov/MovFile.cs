// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.DataReader.Mov
{
    using Primitives;
    using System.IO;

    public struct MovAnimationKeyFrame
    {
        public float KeySeconds;
        public GameBoxVector3 GameBoxTranslation; // Relative translation to parent bone
        public GameBoxQuaternion GameBoxRotation; // Relative rotation to parent bone
        public float[][] GameBoxScale; // 3x3
    }

    public struct MovBoneAnimationTrack
    {
        public int BoneId;
        public string BoneName; // len = 64
        public int AnimationFlags;  // 1 translation, 2 rotation, 4 scale
        public MovAnimationKeyFrame[] KeyFrames;
    }

    public struct MovAnimationEvent
    {
        public float KeySeconds;
        public string Name; // 16 chars max
    }

    public sealed class MovFile
    {
        public float Duration { get; }
        public MovBoneAnimationTrack[] BoneAnimationTracks { get; }
        public MovAnimationEvent[] AnimationEvents { get; }

        public MovFile(float duration,
            MovBoneAnimationTrack[] boneAnimationTracks,
            MovAnimationEvent[] animationEvents)
        {
            Duration = duration;
            BoneAnimationTracks = boneAnimationTracks;
            AnimationEvents = animationEvents;
        }
    }

    public sealed class MovFileReader : IFileReader<MovFile>
    {
        public MovFile Read(GameBoxReader reader, int codepage)
        {
            char[] header = reader.ReadChars(4);
            string headerStr = new string(header[..^1]);

            if (headerStr != "anm")
            {
                throw new InvalidDataException("Invalid MOV(.mov) file: header != anm");
            }

            int version = reader.ReadInt32();
            if (version != 100)
            {
                throw new InvalidDataException("Invalid MOV(.mov) file: version != 100");
            }

            float duration = reader.ReadSingle();
            int numberOfBoneAnimationTracks = reader.ReadInt32();
            int numberOfVertices = reader.ReadInt32();
            int numberOfAnimationEvents = reader.ReadInt32();

            MovAnimationEvent[] animationEvents = new MovAnimationEvent[numberOfAnimationEvents];
            for (int i = 0; i < numberOfAnimationEvents; i++)
            {
                animationEvents[i] = ReadAnimationEvent(reader, codepage);
            }

            MovBoneAnimationTrack[] boneAnimationTracks = new MovBoneAnimationTrack[numberOfBoneAnimationTracks];
            for (int i = 0; i < numberOfBoneAnimationTracks; i++)
            {
                boneAnimationTracks[i] = ReadBoneAnimationTrack(reader, codepage);
            }

            float totalDuration = 0;
            for (int i = 0; i < boneAnimationTracks.Length; i++)
            {
                int numOfKeyFrames = boneAnimationTracks[i].KeyFrames.Length;
                if (numOfKeyFrames > 0)
                {
                    float keySeconds = boneAnimationTracks[i].KeyFrames[numOfKeyFrames - 1].KeySeconds;
                    if (keySeconds > totalDuration)
                    {
                        totalDuration = keySeconds;
                    }
                }
            }

            return new MovFile(totalDuration, boneAnimationTracks, animationEvents);
        }

        private static MovAnimationEvent ReadAnimationEvent(GameBoxReader reader, int codepage)
        {
            return new MovAnimationEvent()
            {
                KeySeconds = reader.ReadSingle(),
                Name = reader.ReadString(16, codepage)
            };
        }

        private static MovBoneAnimationTrack ReadBoneAnimationTrack(GameBoxReader reader, int codepage)
        {
            int boneId = reader.ReadInt32();

            int lengthOfBoneName = reader.ReadInt32();
            string boneName = reader.ReadString(lengthOfBoneName, codepage);

            int numberOfKeyFrames = reader.ReadInt32();
            int animationFlags = reader.ReadInt32();

            MovAnimationKeyFrame[] animationKeyFrames = new MovAnimationKeyFrame[numberOfKeyFrames];
            for (int i = 0; i < animationKeyFrames.Length; i++)
            {
                animationKeyFrames[i] = new MovAnimationKeyFrame()
                {
                    KeySeconds = reader.ReadSingle(),
                    GameBoxTranslation = reader.ReadGameBoxVector3(),
                    GameBoxRotation = new GameBoxQuaternion()
                    {
                        X = reader.ReadSingle(),
                        Y = reader.ReadSingle(),
                        Z = reader.ReadSingle(),
                        W = reader.ReadSingle(),
                    },
                    GameBoxScale = new []
                    {
                        new [] {reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()},
                        new [] {reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()},
                        new [] {reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()},
                    }
                };
            }

            return new MovBoneAnimationTrack()
            {
                BoneId = boneId,
                BoneName = boneName,
                AnimationFlags = animationFlags,
                KeyFrames = animationKeyFrames
            };
        }
    }
}
