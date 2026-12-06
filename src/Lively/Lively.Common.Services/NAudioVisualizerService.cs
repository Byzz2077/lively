using Lively.Models;
using MathNet.Numerics.IntegralTransforms;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;

namespace Lively.Common.Services
{
    //Ref: https://github.com/Quozul/Audio-Visualizer
    //MIT License Copyright (c) 2019 Erwan Le Gloannec.
    public class NAudioVisualizerService : IAudioVisualizerService, IMMNotificationClient
    {
        public event EventHandler<double[]> AudioDataAvailable;

        private readonly int maxSample = 128;
        private WasapiLoopbackCapture capture;
        private readonly List<Complex[]> smooth = new();
        private readonly static int vertical_smoothness = 2;
        private readonly static int horizontal_smoothness = 1;
        private readonly MMDeviceEnumerator deviceEnum = new();
        private string captureDeviceId = null;

        // Spectrum mode (opt-in, "--audio-spectrum"): 64 log-spaced bands per channel, [left 0..63, right 0..63],
        // low to high, the layout Wallpaper Engine uses. The default mode is unchanged.
        private readonly bool spectrumMode;
        private const int spectrumBands = 64;
        private const int spectrumFftSize = 2048;
        private const double spectrumMinHz = 30, spectrumMaxHz = 16000;
        private readonly float[][] spectrumRing = { new float[spectrumFftSize], new float[spectrumFftSize] };
        private int spectrumRingPos;
        private readonly double[] spectrumOut = new double[spectrumBands * 2];
        private readonly Complex[] spectrumFft = new Complex[spectrumFftSize];
        private static readonly double[] hann = CreateHann(spectrumFftSize);
        private long spectrumLastTicks;

        public NAudioVisualizerService() : this(false) { }

        public NAudioVisualizerService(bool spectrum)
        {
            spectrumMode = spectrum;
            var HRESULT = deviceEnum.RegisterEndpointNotificationCallback(this);
            if (HRESULT != 0)
            {
                Debug.WriteLine("Failed to register audio device notifications.");
            }
        }

        public void Start(string deviceId = null)
        {
            try
            {
                captureDeviceId = deviceId;
                capture ??= CreateWasapiLoopbackCapture(captureDeviceId);
                capture?.StartRecording();
            }
            catch (Exception ex) {
                Debug.WriteLine($"Failed to initialize audio visualizer: {ex.Message}");
            }
        }

        public void Stop()
        {
            capture?.StopRecording();
        }

        private WasapiLoopbackCapture CreateWasapiLoopbackCapture(string deviceId)
        {
            var device = GetDeviceById(deviceId);
            var tempCapture = device != null ? new WasapiLoopbackCapture(device) : new WasapiLoopbackCapture();
            tempCapture.DataAvailable += ProcessAudioData;
            tempCapture.RecordingStopped += (s, a) =>
            {
                tempCapture?.Dispose();
            };
            return tempCapture;
        }

        private void ProcessAudioData(object sender, WaveInEventArgs e)
        {
            if (spectrumMode)
            {
                ProcessSpectrum(sender as WasapiLoopbackCapture, e);
                return;
            }

            try
            {
                var buffer = new WaveBuffer(e.Buffer); // save the buffer in the class variable

                int len = buffer.FloatBuffer.Length / 8;

                // fft
                var values = new Complex[len];
                for (int i = 0; i < len; i++)
                    values[i] = new Complex(buffer.FloatBuffer[i], 0.0);
                Fourier.Forward(values, FourierOptions.Default);

                // shift array
                smooth.Add(values);
                if (smooth.Count > vertical_smoothness)
                    smooth.RemoveAt(0);

                var audioData = new double[maxSample];
                for (int i = 0; i < maxSample; i++)
                {
                    audioData[i] = BothSmooth(i);
                }
                AudioDataAvailable?.Invoke(this, audioData);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to process audio data: {ex.Message}");
            }
        }

        private double BothSmooth(int i)
        {
            var s = smooth.ToArray();
            double value = 0;
            for (int h = Math.Max(i - horizontal_smoothness, 0); h < Math.Min(i + horizontal_smoothness, maxSample); h++)
                value += VSmooth(h, s);

            return value / ((horizontal_smoothness + 1) * 2);
        }

        private static double VSmooth(int i, Complex[][] s)
        {
            double value = 0;

            for (int v = 0; v < s.Length; v++)
                value += Math.Abs(s[v] != null ? s[v][i].Magnitude : 0.0);

            return value / s.Length;
        }

        private void ProcessSpectrum(WasapiLoopbackCapture source, WaveInEventArgs e)
        {
            try
            {
                var format = source?.WaveFormat;
                if (format is null || format.Encoding != WaveFormatEncoding.IeeeFloat && format.Encoding != WaveFormatEncoding.Extensible || format.BitsPerSample != 32)
                    return;

                int channels = Math.Max(1, format.Channels);
                var buffer = new WaveBuffer(e.Buffer);
                int frames = e.BytesRecorded / 4 / channels;
                for (int f = 0; f < frames; f++)
                {
                    float left = buffer.FloatBuffer[f * channels];
                    float right = channels > 1 ? buffer.FloatBuffer[f * channels + 1] : left;
                    spectrumRing[0][spectrumRingPos] = left;
                    spectrumRing[1][spectrumRingPos] = right;
                    spectrumRingPos = (spectrumRingPos + 1) % spectrumFftSize;
                }

                // About 60 updates a second is plenty.
                var now = Stopwatch.GetTimestamp();
                if (now - spectrumLastTicks < Stopwatch.Frequency / 60)
                    return;
                spectrumLastTicks = now;

                double binHz = (double)format.SampleRate / spectrumFftSize;
                for (int ch = 0; ch < 2; ch++)
                {
                    var ring = spectrumRing[ch];
                    for (int i = 0; i < spectrumFftSize; i++)
                        spectrumFft[i] = new Complex(ring[(spectrumRingPos + i) % spectrumFftSize] * hann[i], 0);
                    Fourier.Forward(spectrumFft, FourierOptions.NoScaling);

                    for (int b = 0; b < spectrumBands; b++)
                    {
                        double f0 = spectrumMinHz * Math.Pow(spectrumMaxHz / spectrumMinHz, (double)b / spectrumBands);
                        double f1 = spectrumMinHz * Math.Pow(spectrumMaxHz / spectrumMinHz, (double)(b + 1) / spectrumBands);
                        int i0 = Math.Max(1, (int)Math.Floor(f0 / binHz));
                        int i1 = Math.Min(spectrumFftSize / 2 - 1, Math.Max(i0, (int)Math.Ceiling(f1 / binHz) - 1));
                        double peak = 0;
                        for (int i = i0; i <= i1; i++)
                            peak = Math.Max(peak, spectrumFft[i].Magnitude);
                        // Amplitude of a sine relative to full scale (Hann coherent gain 0.5, one-sided spectrum x2),
                        // square root to lift quiet bands, then a quick attack / slow release like a meter.
                        double v = Math.Min(1.5, Math.Sqrt(peak * 4.0 / spectrumFftSize));
                        int k = ch * spectrumBands + b;
                        spectrumOut[k] = v >= spectrumOut[k] ? v : spectrumOut[k] * 0.8 + v * 0.2;
                    }
                }
                AudioDataAvailable?.Invoke(this, (double[])spectrumOut.Clone());
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to process audio spectrum: {ex.Message}");
            }
        }

        private static double[] CreateHann(int n)
        {
            var w = new double[n];
            for (int i = 0; i < n; i++)
                w[i] = 0.5 * (1 - Math.Cos(2 * Math.PI * i / (n - 1)));
            return w;
        }

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render)
            {
                try
                {
                    capture?.StopRecording();
                    //var enumerator = new MMDeviceEnumerator();
                    //var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    capture = CreateWasapiLoopbackCapture(captureDeviceId);
                    capture.StartRecording();
                }
                catch (Exception e)
                {
                    Debug.WriteLine($"Failed to update WasapiLoopbackCapture device: {e.Message}");
                }
            }
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            Debug.WriteLine($"Device state changed: Device Id -> {deviceId} State -> {newState}");
        }

        public void OnDeviceAdded(string pwstrDeviceId)
        {
            Debug.WriteLine($"Device added: {pwstrDeviceId}");
        }

        public void OnDeviceRemoved(string deviceId)
        {
            Debug.WriteLine($"Device removed: {deviceId}");
        }

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
            Debug.WriteLine($"Property Value Changed: formatId -> {key.formatId}  propertyId -> {key.propertyId}");
        }

        public void Dispose()
        {
            deviceEnum?.UnregisterEndpointNotificationCallback(this);
            Stop();
            //Calling dispose outside hangs.
            //capture?.Dispose();
        }

        private static MMDevice GetDeviceById(string id)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                return enumerator.GetDevice(id);
            }
            catch
            {
                // device not found or unavailable
                return null;
            }
        }
    }
}
