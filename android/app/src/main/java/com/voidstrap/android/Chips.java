package com.voidstrap.android;

import android.view.LayoutInflater;
import android.view.View;
import android.widget.HorizontalScrollView;

import com.google.android.material.chip.Chip;
import com.google.android.material.chip.ChipGroup;

final class Chips {
    interface Choice {
        void on(int index);
    }

    private Chips() {
    }

    static void fill(View root, int[] labels, int selected, Choice change) {
        ChipGroup group = root.findViewById(R.id.chips);
        group.removeAllViews();
        group.setSingleSelection(true);
        group.setSelectionRequired(true);
        for (int i = 0; i < labels.length; i++) {
            Chip chip = chip(group, labels[i]);
            chip.setCheckable(true);
            chip.setChecked(i == selected);
        }
        group.setOnCheckedStateChangeListener((g, ids) -> {
            if (ids.isEmpty()) return;
            View chip = g.findViewById(ids.get(0));
            show(root, chip);
            change.on(g.indexOfChild(chip));
        });
        root.post(() -> show(root, group.getChildAt(selected)));
    }

    static void select(View root, int index) {
        Chip chip = (Chip) ((ChipGroup) root.findViewById(R.id.chips)).getChildAt(index);
        if (chip != null) chip.setChecked(true);
    }

    static void action(ChipGroup group, int icon, int label, Runnable run) {
        Chip chip = chip(group, label);
        chip.setChipIconResource(icon);
        chip.setChipIconVisible(true);
        chip.setChipIconSize(Ui.dp(group.getContext(), 18));
        chip.setChipIconTint(android.content.res.ColorStateList.valueOf(Ui.attr(group.getContext(), androidx.appcompat.R.attr.colorPrimary)));
        chip.setIconStartPadding(Ui.dp(group.getContext(), 4));
        chip.setCheckable(false);
        chip.setOnClickListener(v -> run.run());
    }

    static void menu(ChipGroup group, CharSequence title, CharSequence[] labels, int selected, Choice change) {
        Chip chip = chip(group, 0);
        chip.setText(labels[selected]);
        chip.setContentDescription(group.getContext().getString(R.string.pair, title, labels[selected]));
        chip.setCloseIconResource(R.drawable.ic_chevron_down);
        chip.setCloseIconSize(Ui.dp(group.getContext(), 14));
        chip.setCloseIconTint(chip.getTextColors());
        chip.setCloseIconVisible(true);
        chip.setEllipsize(android.text.TextUtils.TruncateAt.END);
        chip.setMaxWidth(Ui.dp(group.getContext(), 260));
        View.OnClickListener open = v -> Ui.alert(group.getContext())
                .setTitle(title)
                .setSingleChoiceItems(labels, selected, (d, i) -> {
                    d.dismiss();
                    if (i != selected) change.on(i);
                })
                .setNegativeButton(R.string.common_cancel, null)
                .show();
        chip.setOnClickListener(open);
        chip.setOnCloseIconClickListener(open);
    }

    private static Chip chip(ChipGroup group, int label) {
        Chip chip = (Chip) LayoutInflater.from(group.getContext()).inflate(R.layout.item_chip, group, false);
        chip.setId(View.generateViewId());
        if (label != 0) chip.setText(label);
        group.addView(chip);
        return chip;
    }

    private static void show(View root, View chip) {
        if (chip == null || !(root instanceof HorizontalScrollView)) return;
        HorizontalScrollView scroll = (HorizontalScrollView) root;
        scroll.smoothScrollTo(chip.getLeft() + chip.getWidth() / 2 - scroll.getWidth() / 2 + scroll.getPaddingLeft(), 0);
    }
}
