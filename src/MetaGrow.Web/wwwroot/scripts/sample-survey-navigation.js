import { reveal as _reveal } from "./sample-import-guide.js";

// Grid paging can render another frame after navigation. Reveal the visible desktop row or mobile card.
export async function revealSurvey(surveyId) {
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    const element = Array.from(document.querySelectorAll(`[data-survey-id="${Number(surveyId)}"]`))
        .find(candidate => candidate.getBoundingClientRect().width > 0 && candidate.getBoundingClientRect().height > 0);
    // The persistent selected-row tint is enough context when returning to the survey list.
    if (element) _reveal(element, false);
}
