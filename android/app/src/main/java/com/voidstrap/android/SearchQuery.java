package com.voidstrap.android;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;

final class SearchQuery {
    private static final int LONGEST_PHRASE = 6;

    private static final class Meaning {
        final int first;
        final int count;
        final String words;
        final double closeness;

        Meaning(int first, int count, String words, double closeness) {
            this.first = first;
            this.count = count;
            this.words = words;
            this.closeness = closeness;
        }
    }

    final String text;
    private final SearchText folded;
    private final boolean[] optional;
    private final List<Meaning> meanings = new ArrayList<>();

    SearchQuery(String text, SearchWords dictionary) {
        this.text = text.trim();
        folded = new SearchText(this.text);
        int count = folded.words.length;
        boolean[] fillers = new boolean[count];
        boolean meaningful = false;
        for (int i = 0; i < count; i++) {
            fillers[i] = dictionary.filler(folded.words[i]);
            meaningful |= !fillers[i];
        }
        optional = meaningful ? fillers : new boolean[count];
        for (int first = 0; first < count; first++) {
            StringBuilder phrase = new StringBuilder();
            for (int length = 1; length <= LONGEST_PHRASE && first + length <= count; length++) {
                if (length > 1) phrase.append(' ');
                phrase.append(folded.words[first + length - 1]);
                for (Map.Entry<String, Double> meaning : dictionary.meanings(phrase.toString()).entrySet())
                    meanings.add(new Meaning(first, length, meaning.getKey(), meaning.getValue()));
            }
        }
    }

    boolean isEmpty() {
        return folded.words.length == 0;
    }

    double score(boolean typos, SearchText[] texts, double[] weights) {
        double[] found = new double[folded.words.length];
        for (int i = 0; i < found.length; i++) found[i] = best(folded.words[i], typos, texts, weights);
        for (Meaning meaning : meanings) {
            double score = best(meaning.words, false, texts, weights) * meaning.closeness;
            if (score > 0) for (int i = meaning.first; i < meaning.first + meaning.count; i++) found[i] = Math.max(found[i], score);
        }
        double total = 0;
        int needed = 0;
        for (int i = 0; i < found.length; i++) {
            if (optional[i]) continue;
            if (found[i] == 0) return 0;
            total += found[i];
            needed++;
        }
        double score = total / needed;
        String title = texts[0].letters;
        if (title.equals(folded.letters)) return score + 0.5;
        if (title.startsWith(folded.letters)) return score + 0.2;
        return score + 0.05 / Math.max(1, texts[0].words.length);
    }

    private static double best(String wanted, boolean typos, SearchText[] texts, double[] weights) {
        double best = 0;
        for (int i = 0; i < texts.length; i++) best = Math.max(best, texts[i].likeness(wanted, typos) * weights[i]);
        return best;
    }

    String corrected(SearchText[] texts) {
        StringBuilder out = new StringBuilder();
        boolean changed = false;
        for (String word : folded.words) {
            String better = null;
            boolean known = false;
            for (SearchText text : texts) known |= text.letters.contains(word);
            for (int i = 0; i < texts.length && !known && better == null; i++) better = texts[i].closest(word);
            changed |= better != null;
            if (out.length() > 0) out.append(' ');
            out.append(better == null ? word : better);
        }
        return changed ? out.toString() : null;
    }
}
