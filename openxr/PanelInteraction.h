// The companion owns mouse input and layout requests. The compositor owns hit
// testing against the current head pose and returns edited panel placements.
struct MouseSample {
    uint32_t heartbeat, gesture, active, x, y, press, left, center;
};
struct MouseHeader {
    volatile uint32_t sequence;
    MouseSample sample;
};
struct EditHeader {
    volatile LONG sequence;
    uint32_t revision;
    Placement hud, window;
};
static_assert(sizeof(MouseHeader) == 36 && sizeof(EditHeader) == 40);

enum class PointerIcon : uint32_t { Dot, Horizontal, Vertical, DiagonalUp, DiagonalDown, Count };

class PanelInteraction {
public:
    bool Read(MouseSample& sample) {
        const auto input = static_cast<const MouseHeader*>(mouse.Open(MouseName, sizeof(MouseHeader)));
        if (!input) return false;
        const uint32_t sequence = input->sequence;
        if (!(sequence & 1)) {
            MemoryBarrier();
            const MouseSample next = input->sample;
            MemoryBarrier();
            if (sequence == input->sequence) cached = next;
        }
        sample = cached;
        return sample.heartbeat && (GetTickCount() | 1u) - sample.heartbeat <= HeartbeatTimeout;
    }

    bool NeedsCenter(const MouseSample& input) {
        if (!centerReady) {
            centerReady = true;
            lastCenter = input.center;
        }
        return lastCenter != input.center;
    }

    void Center(const MouseSample& input, Layout& layout, float hudAspect, float windowAspect) {
        lastCenter = input.center;
        ResetGesture(input);
        float edgesLeft = 5, edgesRight = -5, edgesBottom = 5, edgesTop = -5;
        float minX = 3, maxX = -3, minY = 2, maxY = -2;
        const auto add = [&](const Placement& panel, float aspect) {
            edgesLeft = std::min(edgesLeft, panel.x - panel.width / 2);
            edgesRight = std::max(edgesRight, panel.x + panel.width / 2);
            edgesBottom = std::min(edgesBottom, panel.y - panel.width * aspect / 2);
            edgesTop = std::max(edgesTop, panel.y + panel.width * aspect / 2);
            minX = std::min(minX, panel.x);
            maxX = std::max(maxX, panel.x);
            minY = std::min(minY, panel.y);
            maxY = std::max(maxY, panel.y);
        };
        if (hudAspect) add(layout.hud, hudAspect);
        if (windowAspect) add(layout.window, windowAspect);
        const float dx = std::clamp(-(edgesLeft + edgesRight) / 2, -3 - minX, 3 - maxX);
        const float dy = std::clamp(-(edgesBottom + edgesTop) / 2, -2 - minY, 2 - maxY);
        if (hudAspect) Offset(layout.hud, dx, dy);
        if (windowAspect) Offset(layout.window, dx, dy);
    }

    void EndGesture(const MouseSample& input) { ResetGesture(input); }
    void CancelDrag() { dragged = -1; icon = PointerIcon::Dot; }
    Placement Pointer() const { return {x, y, 1, .015f}; }
    uint32_t PointerTile() const { return static_cast<uint32_t>(icon); }

    bool Move(const MouseSample& input, Layout& layout, const XrPosef& anchor, const XrPosef& head,
              float hudAspect, float windowAspect) {
        if (!tracking || previous.gesture != input.gesture) {
            ResetGesture(input);
            previous.x = previous.y = previous.press = 0;
            tracking = true;
        }
        x = std::clamp(x + Delta(input.x, previous.x) * .0018f, -1.12f, 1.12f);
        y = std::clamp(y - Delta(input.y, previous.y) * .0018f, -.85f, .85f);

        const Ray ray = InPanelSpace(anchor, head, {x, y, -1});
        Placement* panels[] = { &layout.hud, &layout.window };
        const float aspects[] = {hudAspect, windowAspect};
        XrVector2f hit[2]{};
        bool intersects[2]{};
        Grip hoveredGrip{};
        int hovered = -1;
        for (int i = 0; i < 2; ++i) {
            const Placement& panel = *panels[i];
            intersects[i] = aspects[i] && ray.HitPlane(panel.distance, hit[i]);
            if (intersects[i] && HitPanel(panel, aspects[i], hit[i], hoveredGrip)) hovered = i;
        }

        if (!input.left || (dragged >= 0 && !intersects[dragged])) dragged = -1;
        if (input.left && input.press != previous.press && hovered >= 0) {
            dragged = hovered;
            grab = hit[dragged];
            start = *panels[dragged];
            grip = hoveredGrip;
        }
        previous = input;
        icon = dragged >= 0 ? grip.Icon() : hoveredGrip.Icon();
        if (dragged < 0) return false;

        Placement& panel = *panels[dragged];
        const Placement old = panel;
        const float dx = hit[dragged].x - grab.x, dy = hit[dragged].y - grab.y;
        panel = start;
        if (grip.x || grip.y) Resize(panel, grip, dx, dy, aspects[dragged]);
        else Offset(panel, dx, dy);
        return panel.x != old.x || panel.y != old.y || panel.width != old.width;
    }

    void Publish(const Layout& layout, uint32_t revision) {
        auto* output = static_cast<EditHeader*>(edits.Open(EditsName, sizeof(EditHeader), FILE_MAP_WRITE));
        if (!output) return;
        const uint32_t sequence = (static_cast<uint32_t>(output->sequence) & ~1u) + 2u;
        InterlockedExchange(&output->sequence, static_cast<LONG>(sequence | 1u));
        output->revision = revision;
        output->hud = layout.hud;
        output->window = layout.window;
        InterlockedExchange(&output->sequence, static_cast<LONG>(sequence));
    }

private:
    struct Grip {
        float x = 0, y = 0;
        PointerIcon Icon() const {
            if (x && y) return x == y ? PointerIcon::DiagonalUp : PointerIcon::DiagonalDown;
            if (x) return PointerIcon::Horizontal;
            if (y) return PointerIcon::Vertical;
            return PointerIcon::Dot;
        }
    };

    static bool HitPanel(const Placement& panel, float aspect, XrVector2f hit, Grip& hoveredGrip) {
        const float dx = hit.x - panel.x, dy = hit.y - panel.y;
        const float halfWidth = panel.width / 2, halfHeight = halfWidth * aspect;
        const float border = std::min(.055f, .40f * std::min(halfWidth, halfHeight));
        const float tolerance = std::min(.02f, border / 2);
        if (std::abs(dx) > halfWidth + tolerance || std::abs(dy) > halfHeight + tolerance) return false;
        hoveredGrip = {
            std::abs(dx) >= halfWidth - border ? std::copysign(1.0f, dx) : 0,
            std::abs(dy) >= halfHeight - border ? std::copysign(1.0f, dy) : 0
        };
        return true;
    }

    static void Resize(Placement& panel, Grip edge, float dx, float dy, float aspect) {
        const float vertical = edge.y * aspect;
        const float delta = (edge.x * dx + vertical * dy) / (edge.x * edge.x + vertical * vertical);
        float minimum = .15f, maximum = 2.5f;
        // Keep the opposite edge or corner in place, including at placement limits.
        if (edge.x) {
            minimum = std::max(minimum, panel.width - 2 * (3 + edge.x * panel.x));
            maximum = std::min(maximum, panel.width + 2 * (3 - edge.x * panel.x));
        }
        if (edge.y) {
            minimum = std::max(minimum, panel.width - 2 * (2 + edge.y * panel.y) / aspect);
            maximum = std::min(maximum, panel.width + 2 * (2 - edge.y * panel.y) / aspect);
        }
        const float width = std::clamp(panel.width + delta, minimum, maximum);
        const float change = (width - panel.width) / 2;
        Offset(panel, edge.x * change, vertical * change);
        panel.width = width;
    }

    struct Ray {
        XrVector3f origin, direction;
        bool HitPlane(float distance, XrVector2f& hit) const {
            if (direction.z >= -.04f) return false;
            const float t = (-distance - origin.z) / direction.z;
            if (t <= .03f) return false;
            hit = {origin.x + t * direction.x, origin.y + t * direction.y};
            return true;
        }
    };

    static XrVector3f Cross(XrVector3f a, XrVector3f b) {
        return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x};
    }

    static Ray InPanelSpace(const XrPosef& anchor, const XrPosef& head, XrVector3f direction) {
        const auto q = head.orientation;
        const XrVector3f axis{q.x, q.y, q.z};
        const XrVector3f cross = Cross(axis, direction);
        const XrVector3f twist = Cross(axis, cross);
        direction = {direction.x + 2 * (q.w * cross.x + twist.x),
                     direction.y + 2 * (q.w * cross.y + twist.y),
                     direction.z + 2 * (q.w * cross.z + twist.z)};
        const float s = 2 * anchor.orientation.y * anchor.orientation.w;
        const float c = 1 - 2 * anchor.orientation.y * anchor.orientation.y;
        const auto toPanel = [s, c](XrVector3f v) {
            return XrVector3f{c * v.x - s * v.z, v.y, s * v.x + c * v.z};
        };
        const auto a = anchor.position, p = head.position;
        return {toPanel({p.x - a.x, p.y - a.y, p.z - a.z}), toPanel(direction)};
    }

    static int Delta(uint32_t next, uint32_t before) {
        return static_cast<int32_t>(next - before);
    }

    static void Offset(Placement& panel, float dx, float dy) {
        panel.x = std::clamp(panel.x + dx, -3.0f, 3.0f);
        panel.y = std::clamp(panel.y + dy, -2.0f, 2.0f);
    }

    void ResetGesture(const MouseSample& input) {
        previous = input;
        x = y = 0;
        CancelDrag();
        tracking = input.active != 0;
    }

    SharedView mouse, edits;
    MouseSample cached{}, previous{};
    uint32_t lastCenter = 0;
    bool centerReady = false, tracking = false;
    int dragged = -1;
    float x = 0, y = 0;
    XrVector2f grab{};
    Placement start{};
    Grip grip{};
    PointerIcon icon = PointerIcon::Dot;
};
