// MySpaceAudio.BoostEffect: the player's audio boost. Windows' media player can't go past 100%
// volume, so this audio effect (loaded into the player with MediaPlayer.AddAudioEffect) multiplies
// the sound by a gain and soft-limits the peaks so a boosted episode doesn't crackle.
//
// The gain is read on every audio block from the property set the app passes in ("Gain", a
// double, 1 = unchanged), so the app changes it live. The effect writes "Frames" (blocks
// processed) and "Peak" (loudest output sample of the last block) back, for checking it runs.
//
// Registered for the app without the registry: an <activatableClass> entry in app.manifest.

#include <windows.h>
#include <winstring.h>
#include <activation.h>
#include <MemoryBuffer.h>
#include <winrt/base.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Media.h>
#include <winrt/Windows.Media.Effects.h>
#include <winrt/Windows.Media.MediaProperties.h>
#include <algorithm>
#include <cmath>
#include <cstdint>

using namespace winrt;
using namespace winrt::Windows::Foundation;
using namespace winrt::Windows::Foundation::Collections;
using namespace winrt::Windows::Media;
using namespace winrt::Windows::Media::Effects;
using namespace winrt::Windows::Media::MediaProperties;

namespace
{
    constexpr wchar_t ClassName[] = L"MySpaceAudio.BoostEffect";
    constexpr double MaxGain = 4.0; // 400%

    // Below the knee the boosted signal is untouched; above it, it bends smoothly toward 1.0.
    inline float SoftLimit(float x)
    {
        constexpr float knee = 0.8f;
        const float a = std::fabs(x);
        if (a <= knee) return x;
        const float over = (a - knee) / (1.0f - knee);
        const float limited = knee + (1.0f - knee) * std::tanh(over);
        return x < 0 ? -limited : limited;
    }

    struct BoostEffect : implements<BoostEffect, IBasicAudioEffect, IMediaExtension>
    {
        IPropertySet m_settings{ nullptr };
        AudioEncodingProperties m_format{ nullptr };
        uint64_t m_frames = 0;

        void SetProperties(IMap<hstring, IInspectable> const& configuration)
        {
            m_settings = configuration ? configuration.try_as<IPropertySet>() : nullptr;
        }

        bool UseInputFrameForOutput() { return true; }

        IVectorView<AudioEncodingProperties> SupportedEncodingProperties()
        {
            // 32-bit float, the format the decoders hand out; common rates and channel counts.
            auto list = single_threaded_vector<AudioEncodingProperties>();
            for (uint32_t rate : { 48000u, 44100u, 32000u, 24000u, 22050u, 96000u })
                for (uint32_t channels : { 2u, 1u, 6u, 8u })
                {
                    auto p = AudioEncodingProperties::CreatePcm(rate, channels, 32);
                    p.Subtype(L"Float");
                    list.Append(p);
                }
            return list.GetView();
        }

        void SetEncodingProperties(AudioEncodingProperties const& properties) { m_format = properties; }

        double Gain() const
        {
            if (!m_settings) return 1.0;
            auto value = m_settings.TryLookup(L"Gain");
            if (!value) return 1.0;
            auto gain = value.try_as<IReference<double>>();
            if (!gain) return 1.0;
            const double g = gain.Value();
            return std::isfinite(g) ? std::clamp(g, 0.0, MaxGain) : 1.0;
        }

        void ProcessFrame(ProcessAudioFrameContext const& context)
        {
            AudioFrame frame = context.InputFrame();
            const float gain = static_cast<float>(Gain());
            float peak = 0;
            {
                AudioBuffer buffer = frame.LockBuffer(AudioBufferAccessMode::ReadWrite);
                IMemoryBufferReference reference = buffer.CreateReference();
                auto access = reference.as<::Windows::Foundation::IMemoryBufferByteAccess>();
                uint8_t* bytes = nullptr;
                uint32_t capacity = 0;
                check_hresult(access->GetBuffer(&bytes, &capacity));
                const uint32_t count = std::min(buffer.Length(), capacity) / sizeof(float);
                auto* samples = reinterpret_cast<float*>(bytes);
                if (gain != 1.0f)
                    for (uint32_t i = 0; i < count; ++i) samples[i] = SoftLimit(samples[i] * gain);
                for (uint32_t i = 0; i < count; ++i) peak = std::max(peak, std::fabs(samples[i]));
            }
            ++m_frames;
            if (m_settings && (m_frames & 15) == 1) // now and then is enough for a check
            {
                m_settings.Insert(L"Frames", box_value(static_cast<uint64_t>(m_frames)));
                m_settings.Insert(L"Peak", box_value(static_cast<double>(peak)));
            }
        }

        void Close(MediaEffectClosedReason const&) { m_settings = nullptr; }
        void DiscardQueuedFrames() {}
    };

    struct BoostEffectFactory : implements<BoostEffectFactory, winrt::Windows::Foundation::IActivationFactory>
    {
        IInspectable ActivateInstance() { return make<BoostEffect>(); }
    };
}

extern "C" HRESULT __stdcall MySpaceDllGetActivationFactory(HSTRING classId, ::IActivationFactory** factory) noexcept
{
    try
    {
        *factory = nullptr;
        UINT32 length = 0;
        const wchar_t* name = WindowsGetStringRawBuffer(classId, &length);
        if (std::wstring_view(name, length) != ClassName) return REGDB_E_CLASSNOTREG;
        winrt::Windows::Foundation::IActivationFactory created = make<BoostEffectFactory>();
        *factory = static_cast<::IActivationFactory*>(detach_abi(created));
        return S_OK;
    }
    catch (...) { return to_hresult(); }
}

extern "C" HRESULT __stdcall MySpaceDllCanUnloadNow() noexcept { return S_FALSE; }
