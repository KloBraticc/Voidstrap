#ifndef EFFECT_PARAM_HPP_INCLUDED
#define EFFECT_PARAM_HPP_INCLUDED

#include <algorithm>
#include <bit>
#include <charconv>
#include <cstdint>
#include <memory>
#include <string>
#include <type_traits>
#include <utility>
#include <vector>

namespace vkBasalt
{
    // Locale-independent float-to-string (always uses '.' as decimal separator)
    inline std::string floatToString(float v)
    {
        char                       text[32];
        const std::to_chars_result result = std::to_chars(text, text + sizeof(text), v);
        return std::string(text, result.ptr);
    }

    enum class ParamType
    {
        Float,
        FloatVec,   // float2, float3, float4 - uses componentCount
        Int,
        IntVec,     // int2, int3, int4 - uses componentCount
        Uint,       // scalar unsigned int
        UintVec,    // uint2, uint3, uint4 - uses componentCount
        Bool
    };

    // Base class for effect parameters
    class EffectParam
    {
    public:
        virtual ~EffectParam() = default;

        std::string effectName;  // Which effect this belongs to (e.g., "cas", "Clarity.fx")
        std::string name;        // Parameter name (e.g., "casSharpness")
        std::string label;       // Display label (from ui_label or name)
        std::string tooltip;     // ui_tooltip - hover description
        std::string uiType;      // ui_type - "slider", "drag", "combo", etc.
        std::string category;
        std::string text;
        std::vector<std::string> items;  // ui_items - combo box options
        float step = 0.0f;
        int spacing = 0;
        bool categoryClosed = false;
        bool hasRange = false;
        bool hidden = false;

        virtual ParamType getType() const = 0;
        virtual const char* getTypeName() const = 0;
        virtual bool hasChanged() const = 0;
        virtual void resetToDefault() = 0;
        virtual std::vector<std::pair<std::string, std::string>> serialize() const = 0;
        virtual std::unique_ptr<EffectParam> clone() const = 0;
        virtual uint32_t getComponentCount() const = 0;
        virtual uint32_t getComponentBits(uint32_t component) const = 0;
        virtual void setComponentBits(uint32_t component, uint32_t bits) = 0;
        virtual uint32_t getMinimumBits(uint32_t component) const = 0;
        virtual uint32_t getMaximumBits(uint32_t component) const = 0;
    };

    template<typename Param, typename Value, ParamType paramType>
    class ScalarParam : public EffectParam
    {
    public:
        Value value = 0;
        Value defaultValue = 0;
        Value minValue = 0;
        Value maxValue = 1;

        ParamType getType() const override { return paramType; }
        bool hasChanged() const override { return value != defaultValue; }
        void resetToDefault() override { value = defaultValue; }
        uint32_t getComponentCount() const override { return 1; }

        uint32_t getComponentBits(uint32_t) const override { return bitsOf(value); }
        uint32_t getMinimumBits(uint32_t) const override { return bitsOf(minValue); }
        uint32_t getMaximumBits(uint32_t) const override { return bitsOf(maxValue); }

        void setComponentBits(uint32_t, uint32_t bits) override
        {
            if constexpr (std::is_same_v<Value, bool>)
                value = bits != 0;
            else
                value = std::bit_cast<Value>(bits);
        }

        std::vector<std::pair<std::string, std::string>> serialize() const override
        {
            if constexpr (std::is_same_v<Value, bool>)
                return {{"", value ? "true" : "false"}};
            else if constexpr (std::is_same_v<Value, float>)
                return {{"", floatToString(value)}};
            else
                return {{"", std::to_string(value)}};
        }

        std::unique_ptr<EffectParam> clone() const override
        {
            return std::make_unique<Param>(static_cast<const Param&>(*this));
        }

    private:
        static uint32_t bitsOf(Value number)
        {
            if constexpr (std::is_same_v<Value, bool>)
                return number ? 1 : 0;
            else
                return std::bit_cast<uint32_t>(number);
        }
    };

    template<typename Param, typename Value, ParamType paramType>
    class VectorParam : public EffectParam
    {
    public:
        uint32_t componentCount = 2;  // 2, 3, or 4
        Value value[4] = {};
        Value defaultValue[4] = {};
        Value minValue[4] = {};
        Value maxValue[4] = {1, 1, 1, 1};

        ParamType getType() const override { return paramType; }
        bool hasChanged() const override { return !std::equal(value, value + componentCount, defaultValue); }
        void resetToDefault() override { std::copy(defaultValue, defaultValue + componentCount, value); }
        uint32_t getComponentCount() const override { return componentCount; }
        uint32_t getComponentBits(uint32_t component) const override { return std::bit_cast<uint32_t>(value[component]); }
        void setComponentBits(uint32_t component, uint32_t bits) override { value[component] = std::bit_cast<Value>(bits); }
        uint32_t getMinimumBits(uint32_t component) const override { return std::bit_cast<uint32_t>(minValue[component]); }
        uint32_t getMaximumBits(uint32_t component) const override { return std::bit_cast<uint32_t>(maxValue[component]); }

        std::vector<std::pair<std::string, std::string>> serialize() const override
        {
            std::vector<std::pair<std::string, std::string>> result;
            for (uint32_t i = 0; i < componentCount; i++)
            {
                const std::string key = name + "[" + std::to_string(i) + "]";
                if constexpr (std::is_same_v<Value, float>)
                    result.push_back({key, floatToString(value[i])});
                else
                    result.push_back({key, std::to_string(value[i])});
            }
            return result;
        }

        std::unique_ptr<EffectParam> clone() const override
        {
            return std::make_unique<Param>(static_cast<const Param&>(*this));
        }
    };

    class FloatParam : public ScalarParam<FloatParam, float, ParamType::Float>
    {
    public:
        const char* getTypeName() const override { return "FLOAT"; }
    };

    class FloatVecParam : public VectorParam<FloatVecParam, float, ParamType::FloatVec>
    {
    public:
        const char* getTypeName() const override
        {
            return componentCount == 2 ? "FLOAT2" : componentCount == 3 ? "FLOAT3" : "FLOAT4";
        }
    };

    class IntParam : public ScalarParam<IntParam, int, ParamType::Int>
    {
    public:
        const char* getTypeName() const override { return "INT"; }
    };

    class IntVecParam : public VectorParam<IntVecParam, int, ParamType::IntVec>
    {
    public:
        const char* getTypeName() const override
        {
            return componentCount == 2 ? "INT2" : componentCount == 3 ? "INT3" : "INT4";
        }
    };

    class UintParam : public ScalarParam<UintParam, uint32_t, ParamType::Uint>
    {
    public:
        const char* getTypeName() const override { return "UINT"; }
    };

    class UintVecParam : public VectorParam<UintVecParam, uint32_t, ParamType::UintVec>
    {
    public:
        const char* getTypeName() const override
        {
            return componentCount == 2 ? "UINT2" : componentCount == 3 ? "UINT3" : "UINT4";
        }
    };

    class BoolParam : public ScalarParam<BoolParam, bool, ParamType::Bool>
    {
    public:
        const char* getTypeName() const override { return "BOOL"; }
    };

    // Helper to clone a vector of params
    inline std::vector<std::unique_ptr<EffectParam>> cloneParams(const std::vector<std::unique_ptr<EffectParam>>& params)
    {
        std::vector<std::unique_ptr<EffectParam>> result;
        result.reserve(params.size());
        for (const auto& p : params)
            result.push_back(p->clone());
        return result;
    }

} // namespace vkBasalt

#endif // EFFECT_PARAM_HPP_INCLUDED
