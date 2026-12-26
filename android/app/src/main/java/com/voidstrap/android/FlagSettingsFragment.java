package com.voidstrap.android;

import android.os.Bundle;
import android.view.View;
import android.widget.FrameLayout;
import android.widget.LinearLayout;

import androidx.annotation.NonNull;
import androidx.annotation.Nullable;

public final class FlagSettingsFragment extends Page {
    static final int POPULAR = 0;
    static final int GRAPHICS = 1;
    static final int PERFORMANCE = 2;
    static final int WORLD = 3;
    static final int INTERFACE = 4;
    static final int ADVANCED = 5;

    private static final String STATE_SECTION = "section";
    private static final int[] SECTIONS = {R.string.flags_popular, R.string.presets_section_graphics, R.string.presets_performance, R.string.flags_world, R.string.presets_section_interface, R.string.flags_advanced};

    private FlagPresets presets;
    private Row access;
    private Row editor;
    private int section;
    private String shown = "";

    public FlagSettingsFragment() {
        super(R.layout.fragment_flag_settings);
    }

    @Override
    public void onViewCreated(@NonNull View v, @Nullable Bundle saved) {
        if (saved != null) section = saved.getInt(STATE_SECTION);
        LinearLayout head = v.findViewById(R.id.flag_settings_head);
        access = Row.inflate(head);
        head.addView(access.view);
        editor = Row.inflate(head);
        editor.chevron.setVisibility(View.VISIBLE);
        editor.view.setOnClickListener(x -> ((MainActivity) host()).go(R.id.nav_flag_editor));
        head.addView(editor.view);
        presets = new FlagPresets(host(), store, this::commit);
        ((FrameLayout) v.findViewById(R.id.flag_settings_presets)).addView(presets.view());
        shown = "";
        Chips.fill(v.findViewById(R.id.flag_settings_chips), SECTIONS, section, i -> {
            section = i;
            presets.show(i);
            LiveTranslator.translateTree(presets.view());
            v.findViewById(R.id.flag_settings_scroll).scrollTo(0, 0);
        });
    }

    @Override
    public void onSaveInstanceState(@NonNull Bundle out) {
        super.onSaveInstanceState(out);
        out.putInt(STATE_SECTION, section);
    }

    @Override
    protected void open(int section) {
        Chips.select(requireView().findViewById(R.id.flag_settings_chips), section);
    }

    private String signature() {
        Flags.Profile p = store.flags.active();
        return p.id + p.valuesJson();
    }

    private void commit() {
        Flags.Profile p = store.flags.active();
        p.updated = System.currentTimeMillis();
        store.saveFlags();
        shown = signature();
        FlagWriter.setRemovedFromRoblox(requireContext(), false);
        store.changed();
    }

    @Override
    protected void refresh() {
        FlagSync.bindAccess(host(), access);
        access.view.setVisibility(Pending.reachable(requireContext()) ? View.GONE : View.VISIBLE);
        Flags.Profile p = store.flags.active();
        editor.set(R.drawable.ic_flag, getString(R.string.flags_title), getString(R.string.flags_editor_body, p.name, getResources().getQuantityString(R.plurals.flags_count, p.values.size(), p.values.size())));
        FlagSync.ask(this);
        String now = signature();
        if (now.equals(shown)) return;
        shown = now;
        presets.show(section);
    }
}
