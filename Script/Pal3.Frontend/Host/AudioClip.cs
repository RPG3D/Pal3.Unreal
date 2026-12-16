namespace Pal3.Presentation
{
    public class AudioClip
    {
        public string name = "";
        public float length;

        // Compressed bytes handed to the UE audio helper (decoded there via
        // dr_libs / RIFF parser). audioType follows Unity's AudioType enum:
        // 7 = WAV, 6 = MPEG.
        public byte[]? rawData;
        public int audioType;

        public void Destroy()
        {
            rawData = null;
        }

        /// <summary>Builds a clip from the bytes read out of the CPK archives.</summary>
        public static AudioClip FromCompressedData(string clipName, byte[]? data, int type)
        {
            return new AudioClip
            {
                name = clipName,
                rawData = data,
                audioType = type,
                length = data != null ? EstimateLength(data, type) : 0f,
            };
        }

        private static float EstimateLength(byte[] data, int type)
        {
            if (type == 7) // WAV
            {
                int sampleRate = 22050, channels = 2, bits = 16, dataSize = 0;
                for (int pos = 12; pos + 8 <= data.Length;)
                {
                    string id = System.Text.Encoding.ASCII.GetString(data, pos, 4);
                    int size = data[pos + 4] | (data[pos + 5] << 8) | (data[pos + 6] << 16) | (data[pos + 7] << 24);
                    int body = pos + 8;
                    if (id == "fmt " && body + 16 <= data.Length)
                    {
                        channels = data[body + 2] | (data[body + 3] << 8);
                        sampleRate = data[body + 4] | (data[body + 5] << 8) |
                                     (data[body + 6] << 16) | (data[body + 7] << 24);
                        bits = data[body + 14] | (data[body + 15] << 8);
                    }
                    else if (id == "data")
                    {
                        dataSize = System.Math.Min(size, System.Math.Max(0, data.Length - body));
                        break;
                    }
                    int advance = 8 + size + ((size & 1) == 1 ? 1 : 0);
                    if (advance <= 8) break;
                    pos += advance;
                }

                int bytesPerSecond = System.Math.Max(1, sampleRate * channels * System.Math.Max(1, bits / 8));
                return dataSize > 0 ? (float)dataSize / bytesPerSecond : 0f;
            }

            // MPEG: rough estimate at 128 kbps (only used for loop pacing).
            return data.Length > 0 ? data.Length / (128f * 1024f / 8f) : 0f;
        }
    }

    public enum AudioRolloffMode { Logarithmic = 0, Linear = 1, Custom = 2 }
}
