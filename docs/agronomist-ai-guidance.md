# Agronomist guidance for suggested key actions

Received 3 December 2026. Action-writing guidance is active in prompt version `soil-key-actions-v3`, alongside MetaGrow's existing evidence, privacy and review rules. Key-action suggestions preserve reviewed rates. Product-rate guidance is now used separately by the explicitly requested **AI Rate Grouping** preview (`soil-rate-grouping-v1`).

## Original action-writing instructions

> The summary action should only be one sentence long, positive and unless there are only 2 or less items to discuss then do not mention any metrics.
>
> Do not name more than 5 blocks in an action. If more than 5 just be generic and refer to the product recommendations table.
>
> Each action item (other than summary) should be no more than 3 sentences. The first sentence describes what element or elements are low. The third sentence describes the product to be used in this situation and if possible why to use this product and not another. The second sentence should be an explanation of why you should have that element corrected. Eg: Having potassium in the target range will improve yields or When boron is at sufficient levels it helps with calcium uptake.

The active prompt orders detailed advice as problem, supported correction benefit, then the existing product and supported selection rationale. Unsupported benefit/comparison sentences are omitted. Excesses and inverse targets retain their true direction. The two supplied examples are separately labelled general guidance facts, supplied only when included readings show the relevant deficiency; they are not yield guarantees or evidence of another deficiency. Each action must still cite actual report facts. More than two detailed items requires a general Summary without individual metrics. Server validation checks sentence counts, numerical Summary claims, named-block limits and generic wording for evidence covering more than five blocks; natural-language meaning remains subject to agronomist review.

## Product recommendations — separate reviewed grouping preview

> Rates of products should try to be similar across deferent blocks while reaching target for that element/s and not being excessive in amounts applied to not cause a larger cost. For example if you have 10 blocks with a lime recommendation with the following T/Ha - 1,1,2,2,3,3,4,4.5,5,6 then perhaps you can go 2,2,2,2,3,3,5,5,5,5. We want less different rates used as possible without the blocks reaching target for that element/s and not being excessive in amounts applied.

Following the separate feature request, AI Rate Grouping uses this guidance to propose fewer existing positive rate bands for each product and crop. Increases and decreases are allowed for agronomist review, including rates below calculated requirements. Zero-rate applications and excluded blocks remain unchanged. No post-application target or actual cost model is available, so neither target attainment nor cost savings are claimed. This interprets the final sentence as seeking fewer practical rates while respecting individual requirements and avoiding excess; it does not guarantee that every target will be met.

Pending proposals appear in the same table as saved recommendations, directly under each affected product as an **(AI)** row. Changed cells show signed kg/ha differences underneath their proposed values, without percentages. Warning icons explain below-calculated proposals in tooltips. Compact ticks apply a product row or block column; **Apply All** applies the remainder. Each apply rechecks the revision, workflow and fresh input fingerprint, validates the protected actor-bound proposal and selection, then saves one new Ready for QA revision through the normal audited edit service. Unused suggestions receive a receipt bound to that saved revision without a new model request. Existing key actions, material choices, exclusions and unrelated overrides are retained. The agronomist must review existing action wording against changed rates before QA. Key-action generation itself never proposes or applies grouped rates.
